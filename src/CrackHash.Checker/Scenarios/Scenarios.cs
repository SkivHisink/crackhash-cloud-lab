using CrackHash.Checker.Probes;

namespace CrackHash.Checker.Scenarios;

public interface IScenario
{
    string Id { get; }

    string Title { get; }

    Task RunAsync(CheckContext ctx, CancellationToken ct);
}

public static class ScenarioCatalog
{
    public static IReadOnlyList<IScenario> All { get; } =
    [
        new Smoke(),
        new ManagerDown(),
        new MongoPrimaryDown(),
        new MajorityUnavailable(),
        new BrokerRestart(),
        new BrokerDownOnSubmit(),
        new WorkerKilled(),
        new ScaleOut(),
        new PersistentVolumes(),
    ];

    public static IReadOnlyList<IScenario> Select(IReadOnlyCollection<string> ids) =>
        ids.Count == 0 ? All : All.Where(s => s.Id == "smoke" || ids.Contains(s.Id)).ToList();
}

/// <summary>Baseline + calibration: the API works, and how long a long request takes for this implementation.</summary>
public sealed class Smoke : IScenario
{
    public string Id => "smoke";

    public string Title => "API отвечает правильно; калибровка скорости";

    public async Task RunAsync(CheckContext ctx, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        var (id4, word4) = await ctx.SubmitAsync(4, ct, TimeSpan.FromMinutes(2));
        await ctx.ExpectReadyAsync(id4, word4, TimeSpan.FromMinutes(3), ct);
        var d4 = (DateTime.UtcNow - started).TotalSeconds;
        ctx.CompletedRequest = (id4, word4);
        await ctx.IdentifyWorkerQueuesAsync(ct);

        started = DateTime.UtcNow;
        var (id5, word5) = await ctx.SubmitAsync(5, ct);

        // While the request runs, measure how long workers actually hold tasks (unacked deliveries):
        // that is the compute time, which grows 36x per extra character. End-to-end latency is not used
        // for this, because storage/network overhead does not grow with the word length.
        using var sampling = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var busySampler = SampleBusyAsync(ctx, sampling.Token);
        try
        {
            await ctx.ExpectReadyAsync(id5, word5, TimeSpan.FromMinutes(20), ct);
        }
        finally
        {
            await sampling.CancelAsync();
        }

        var busy = await busySampler;
        var d5 = Math.Max(1, (DateTime.UtcNow - started).TotalSeconds);

        // A failure must hit the system while workers are busy: aim for a compute window of at least ~25s.
        int length;
        double expected;
        if (busy >= 25)
        {
            (length, expected) = (5, d5);
        }
        else if (busy > 0)
        {
            (length, expected) = (6, d5 - busy + busy * 36);
        }
        else
        {
            (length, expected) = (6, d5 * 36); // nothing observed in flight (e.g. auto-ack): fall back to latency
        }

        if (expected > 1500)
        {
            (length, expected) = (5, d5); // too slow for length 6: inject earlier instead of waiting for hours
        }

        ctx.Calibration = new Reporting.Calibration(Math.Round(d4, 1), Math.Round(d5, 1), length, Math.Round(expected), Math.Round(expected * 3 + 180));
        ctx.Evidence($"calibration: maxLength 5 took {d5:F0}s, workers busy ~{busy:F0}s → fault scenarios use maxLength {length} (~{expected:F0}s per request, timeout {ctx.LongTimeout.TotalSeconds:F0}s)");
    }

    private static async Task<double> SampleBusyAsync(CheckContext ctx, CancellationToken ct)
    {
        var busy = TimeSpan.Zero;
        var last = DateTime.UtcNow;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var queues = await ctx.Rabbit.ListQueuesAsync(ct);
                var now = DateTime.UtcNow;
                if (queues is not null && ctx.WorkersHoldTasks(queues))
                {
                    busy += now - last;
                }

                last = now;
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // request finished
        }

        return busy.TotalSeconds;
    }
}

/// <summary>Task 2, case 1: results produced while the manager is down wait in the queue and are picked up after restart.</summary>
public sealed class ManagerDown : IScenario
{
    public string Id => "manager_down";

    public string Title => "Менеджер остановлен посреди запроса: результаты не теряются";

    public async Task RunAsync(CheckContext ctx, CancellationToken ct)
    {
        var replicas = await ctx.Kubectl.GetReplicasAsync("deployment/manager", ct);
        var (id, word) = await ctx.SubmitAsync(ctx.Calibration.LongLength, ct);
        await ctx.WaitWorkersBusyAsync(TimeSpan.FromSeconds(60), ct);

        await ctx.Kubectl.ScaleAsync("deployment/manager", 0, ct);
        try
        {
            await ctx.WaitNoPodsAsync("deployment/manager", TimeSpan.FromSeconds(90), ct);
            ctx.Log($"manager stopped (all {replicas} replica(s))");

            // Evidence: some queue without consumers (the results queue) fills up while the manager is away.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(90, ctx.Calibration.ExpectedLongSeconds * 1.5));
            var observed = false;
            while (DateTime.UtcNow < deadline && !observed)
            {
                var queues = await ctx.QueuesAsync(ct);
                var waiting = queues.Where(q => q.Consumers == 0 && q.Ready > 0).ToList();
                if (waiting.Count > 0)
                {
                    ctx.Evidence($"while the manager is down, results wait in the broker: {RabbitProbe.Format(waiting)}");
                    observed = true;
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                }
            }

            if (!observed)
            {
                ctx.Log("no queued results observed during downtime (workers may still be busy)");
            }
        }
        finally
        {
            await ctx.Kubectl.ScaleAsync("deployment/manager", replicas, CancellationToken.None);
            ctx.Log($"manager started again ({replicas} replica(s))");
        }

        // Do not fail on a slow rollout: what matters is that the same request completes.
        var rollout = await ctx.Kubectl.RolloutStatusAsync("deployment/manager", TimeSpan.FromMinutes(3), ct);
        ctx.Log(rollout.Ok ? "manager is available again" : $"manager rollout is still in progress: {rollout.Describe()}");
        await ctx.ExpectReadyAsync(id, word, ctx.LongTimeout, ct);
    }
}

/// <summary>Task 2, case 2: losing the MongoDB primary elects a new one and the system keeps working.</summary>
public sealed class MongoPrimaryDown : IScenario
{
    public string Id => "mongo_primary_down";

    public string Title => "Потерян primary MongoDB: выбран новый, запросы работают";

    public async Task RunAsync(CheckContext ctx, CancellationToken ct)
    {
        var (id, word) = await ctx.SubmitAsync(ctx.Calibration.LongLength, ct);
        await ctx.WaitWorkersBusyAsync(TimeSpan.FromSeconds(60), ct);

        var old = await ctx.Mongo.FindPrimaryPodAsync(null, ct) ?? throw new ScenarioFailedException("replica set has no primary before the failure");
        var kill = await ctx.Kubectl.KillPodAsync(old, ct);
        ctx.Log($"primary {old} killed: {kill.Describe()}");

        string? @new = null;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            @new = await ctx.Mongo.FindPrimaryPodAsync(old, ct);
            if (@new is not null && @new != old)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }

        if (@new is null || @new == old)
        {
            throw new ScenarioFailedException($"no new primary elected within 90s after losing {old}");
        }

        ctx.Evidence($"replica set elected a new primary: {@new} (was {old})");

        var (shortId, shortWord) = await ctx.SubmitAsync(4, ct, TimeSpan.FromSeconds(90));
        ctx.Evidence($"new request {shortId} accepted after failover");
        await ctx.ExpectReadyAsync(shortId, shortWord, ctx.ShortTimeout + ctx.LongTimeout, ct);
        await ctx.ExpectReadyAsync(id, word, ctx.LongTimeout, ct);
        await ctx.WaitRolloutAsync("statefulset/mongo", TimeSpan.FromMinutes(5), ct);
    }
}

/// <summary>Task 2, case 3: messages in the broker survive its restart (durable queues + persistent messages + PVC).</summary>
public sealed class BrokerRestart : IScenario
{
    public string Id => "rabbit_restart";

    public string Title => "RabbitMQ перезапущен с задачами в очереди: ничего не потеряно";

    public async Task RunAsync(CheckContext ctx, CancellationToken ct)
    {
        var workers = await ctx.Kubectl.GetReplicasAsync("deployment/worker", ct);
        await using (await ctx.SuspendAutoscalingAsync("worker", ct))
        {
            await ctx.Kubectl.ScaleAsync("deployment/worker", 0, ct);
            try
            {
                await ctx.WaitNoPodsAsync("deployment/worker", TimeSpan.FromSeconds(120), ct);
                ctx.Log("all workers stopped: tasks have to wait in the queue");

                var (id, word) = await ctx.SubmitAsync(5, ct);
                long before = 0;
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
                while (DateTime.UtcNow < deadline && before == 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), ct);
                    before = (await ctx.QueuesAsync(ct)).Where(q => q.Consumers == 0).Sum(q => q.Ready);
                }

                if (before == 0)
                {
                    throw new ScenarioFailedException("tasks of the new request never appeared in a queue while no workers were running");
                }

                await Task.Delay(TimeSpan.FromSeconds(3), ct); // let the remaining parts arrive
                before = (await ctx.QueuesAsync(ct)).Where(q => q.Consumers == 0).Sum(q => q.Ready);
                ctx.Log($"{before} message(s) queued; restarting RabbitMQ");

                var restart = await ctx.Kubectl.DeletePodAsync("rabbitmq-0", ct);
                ctx.Log($"rabbitmq-0 restarted: {restart.Describe()}");
                await ctx.WaitRolloutAsync("statefulset/rabbitmq", TimeSpan.FromMinutes(5), ct);

                var after = (await ctx.QueuesAsync(ct, TimeSpan.FromMinutes(2))).Where(q => q.Consumers == 0).Sum(q => q.Ready);
                ctx.Evidence($"queued messages before restart: {before}, after restart: {after}");
                if (after < before)
                {
                    throw new ScenarioFailedException($"RabbitMQ restart lost {before - after} message(s): queues or messages are not durable/persistent");
                }

                await ctx.Kubectl.ScaleAsync("deployment/worker", workers, CancellationToken.None);
                ctx.Log($"workers started again ({workers})");
                await ctx.ExpectReadyAsync(id, word, ctx.ShortTimeout, ct);
            }
            finally
            {
                await ctx.Kubectl.ScaleAsync("deployment/worker", workers, CancellationToken.None);
            }
        }

        await ResultsSurviveRestartAsync(ctx, ct);
    }

    /// <summary>
    /// Second half: results that workers already produced (their tasks are acknowledged) must survive a broker
    /// restart too — persistent task messages alone are not enough.
    /// </summary>
    private static async Task ResultsSurviveRestartAsync(CheckContext ctx, CancellationToken ct)
    {
        var managers = await ctx.Kubectl.GetReplicasAsync("deployment/manager", ct);
        var (id, word) = await ctx.SubmitAsync(5, ct);
        await ctx.Kubectl.ScaleAsync("deployment/manager", 0, ct);
        try
        {
            await ctx.WaitNoPodsAsync("deployment/manager", TimeSpan.FromSeconds(120), ct);
            ctx.Log("manager stopped: worker results have to wait in the broker");

            long before = 0;
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(120, ctx.Calibration.Length5Seconds * 3));
            while (DateTime.UtcNow < deadline)
            {
                var queues = await ctx.QueuesAsync(ct);
                before = queues.Where(q => q.Consumers == 0 && !ctx.WorkerQueues.Contains(q.Name)).Sum(q => q.Ready);
                var workLeft = queues.Where(q => ctx.WorkerQueues.Contains(q.Name)).Sum(q => q.Ready + q.Unacked);
                if (before > 0 && workLeft == 0)
                {
                    break; // all parts computed, every result is waiting in the broker
                }

                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }

            if (before == 0)
            {
                throw new ScenarioFailedException("no worker results were waiting in the broker while the manager was stopped");
            }

            var restart = await ctx.Kubectl.DeletePodAsync("rabbitmq-0", ct);
            ctx.Log($"rabbitmq-0 restarted with {before} result(s) queued: {restart.Describe()}");
            await ctx.WaitRolloutAsync("statefulset/rabbitmq", TimeSpan.FromMinutes(5), ct);
            var after = (await ctx.QueuesAsync(ct, TimeSpan.FromMinutes(2)))
                .Where(q => q.Consumers == 0 && !ctx.WorkerQueues.Contains(q.Name)).Sum(q => q.Ready);
            ctx.Evidence($"worker results queued before restart: {before}, after restart: {after}");
            if (after < before)
            {
                throw new ScenarioFailedException($"RabbitMQ restart lost {before - after} worker result(s): results are not persistent");
            }
        }
        finally
        {
            await ctx.Kubectl.ScaleAsync("deployment/manager", managers, CancellationToken.None);
        }

        await ctx.WaitRolloutAsync("deployment/manager", TimeSpan.FromMinutes(3), ct);
        await ctx.ExpectReadyAsync(id, word, ctx.ShortTimeout, ct);
    }
}

/// <summary>Task 2, requirement 4.1: with the broker down, requests are still accepted and sent later (outbox).</summary>
public sealed class BrokerDownOnSubmit : IScenario
{
    public string Id => "broker_down_on_submit";

    public string Title => "RabbitMQ недоступен при приёме запроса: запрос принят и отправлен после восстановления";

    public async Task RunAsync(CheckContext ctx, CancellationToken ct)
    {
        await ctx.Kubectl.ScaleAsync("statefulset/rabbitmq", 0, ct);
        string id, word;
        try
        {
            await ctx.WaitNoPodsAsync("statefulset/rabbitmq", TimeSpan.FromSeconds(120), ct);
            ctx.Log("RabbitMQ stopped");
            (id, word) = await ctx.SubmitAsync(4, ct, TimeSpan.FromSeconds(60));
            var status = await ctx.Api.GetStatusAsync(id, ct);
            ctx.Evidence($"request {id} accepted while the broker is down (status {status?.Status ?? "?"})");

            // The pending tasks must be stored durably, not kept in the manager's memory: restart the manager
            // while the broker is still down.
            var managers = await ctx.Kubectl.GetReplicasAsync("deployment/manager", ct);
            await ctx.Kubectl.ScaleAsync("deployment/manager", 0, ct);
            try
            {
                await ctx.WaitNoPodsAsync("deployment/manager", TimeSpan.FromSeconds(120), ct);
                ctx.Log("manager restarted while the broker is still down");
            }
            finally
            {
                await ctx.Kubectl.ScaleAsync("deployment/manager", managers, CancellationToken.None);
            }

            await ctx.WaitRolloutAsync("deployment/manager", TimeSpan.FromMinutes(3), ct);
        }
        finally
        {
            await ctx.Kubectl.ScaleAsync("statefulset/rabbitmq", 1, CancellationToken.None);
            ctx.Log("RabbitMQ started again");
        }

        await ctx.WaitRolloutAsync("statefulset/rabbitmq", TimeSpan.FromMinutes(5), ct);
        await ctx.ExpectReadyAsync(id, word, ctx.ShortTimeout, ct);
    }
}

/// <summary>Task 2, case 4: a worker that dies mid-task does not lose the task (manual acks).</summary>
public sealed class WorkerKilled : IScenario
{
    public string Id => "worker_killed";

    public string Title => "Воркер убит посреди задачи: задача доставлена повторно";

    public async Task RunAsync(CheckContext ctx, CancellationToken ct)
    {
        var (id, word) = await ctx.SubmitAsync(ctx.Calibration.LongLength, ct);

        // With manual acknowledgements a task being processed is "unacknowledged" for the whole computation.
        // Never seeing that on a request this long means tasks are acknowledged on delivery (auto-ack).
        if (!await ctx.WaitWorkersBusyAsync(TimeSpan.FromSeconds(60), ct))
        {
            throw new ScenarioFailedException(
                "no task was ever in flight (unacknowledged) while workers computed a long request: tasks are acknowledged before processing, a crashed worker would lose them");
        }

        var selector = await ctx.Kubectl.GetSelectorAsync("deployment/worker", ct);
        var victim = (await ctx.Kubectl.GetPodNamesAsync(selector, runningOnly: true, ct)).FirstOrDefault()
            ?? throw new InfraException("no running worker pod to kill");
        var before = await ctx.QueuesAsync(ct);
        var kill = await ctx.Kubectl.KillPodAsync(victim, ct);
        if (!kill.Ok)
        {
            throw new InfraException($"could not kill worker {victim}: {kill.Describe()}");
        }

        ctx.Log($"worker {victim} killed without graceful shutdown");
        ctx.Evidence($"queues at the moment of the kill: {RabbitProbe.Format(before)}");

        await ctx.ExpectReadyAsync(id, word, ctx.LongTimeout, ct);
    }
}

/// <summary>Lab 3: adding workers on the fly speeds up processing and keeps results correct.</summary>
public sealed class ScaleOut : IScenario
{
    public string Id => "scale_out";

    public string Title => "Добавлены воркеры посреди запроса: новые поды берут задачи, ответ верный";

    public async Task RunAsync(CheckContext ctx, CancellationToken ct)
    {
        var workers = await ctx.Kubectl.GetReplicasAsync("deployment/worker", ct);
        await using (await ctx.SuspendAutoscalingAsync("worker", ct))
        {
            try
            {
                var (id, word) = await ctx.SubmitAsync(ctx.Calibration.LongLength, ct);
                await ctx.WaitWorkersBusyAsync(TimeSpan.FromSeconds(60), ct);
                async Task<long> WorkerConsumersAsync() => (await ctx.QueuesAsync(ct))
                    .Where(q => ctx.WorkerQueues.Count == 0 || ctx.WorkerQueues.Contains(q.Name))
                    .Select(q => q.Consumers).DefaultIfEmpty(0).Max();

                var consumersBefore = await WorkerConsumersAsync();
                var selector = await ctx.Kubectl.GetSelectorAsync("deployment/worker", ct);
                var podsBefore = (await ctx.Kubectl.GetPodNamesAsync(selector, runningOnly: false, ct)).ToHashSet();

                await ctx.Kubectl.ScaleAsync("deployment/worker", workers + 1, ct);
                await ctx.WaitRolloutAsync("deployment/worker", TimeSpan.FromMinutes(3), ct);

                // A started pod still has to connect to the broker; on a node saturated by other checks this takes
                // well over a minute, so the bound is generous — a worker that never consumes fails either way.
                var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(3);
                long consumersAfter = consumersBefore;
                while (DateTime.UtcNow < deadline && consumersAfter <= consumersBefore)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), ct);
                    consumersAfter = await WorkerConsumersAsync();
                }

                ctx.Evidence($"workers scaled {workers} → {workers + 1}; task queue consumers {consumersBefore} → {consumersAfter}");
                if (consumersAfter <= consumersBefore)
                {
                    var newPod = (await ctx.Kubectl.GetPodNamesAsync(selector, runningOnly: false, ct)).FirstOrDefault(p => !podsBefore.Contains(p));
                    if (newPod is not null)
                    {
                        var logs = await ctx.Kubectl.RunNsAsync(["logs", newPod, "--tail=5"], ct: ct);
                        ctx.Evidence($"new worker {newPod}, last log lines: {logs.Describe()}");
                    }

                    throw new ScenarioFailedException("the new worker did not start consuming tasks within 3 minutes");
                }

                await ctx.ExpectReadyAsync(id, word, ctx.LongTimeout, ct);
            }
            finally
            {
                await ctx.Kubectl.ScaleAsync("deployment/worker", workers, CancellationToken.None);
            }
        }
    }
}

/// <summary>Lab 3: state lives on PersistentVolumes — recreating every stateful pod keeps finished results.</summary>
public sealed class PersistentVolumes : IScenario
{
    public string Id => "persistent_volumes";

    public string Title => "Все поды MongoDB и RabbitMQ пересозданы: сохранённые результаты на месте";

    public async Task RunAsync(CheckContext ctx, CancellationToken ct)
    {
        var (id, word) = ctx.CompletedRequest ?? throw new ScenarioFailedException("no completed request from the smoke test to look up");

        // All members at once: with a rolling restart, members on emptyDir could resync from the others
        // and hide the missing volume. Deleted together, only data on PersistentVolumes can survive.
        string[] pods = [.. ctx.Mongo.Pods, "rabbitmq-0"];
        var delete = await ctx.Kubectl.RunNsAsync(["delete", "pod", .. pods, "--wait=false"], ct: ct);
        if (!delete.Ok)
        {
            throw new InfraException($"could not delete stateful pods: {delete.Describe()}");
        }

        ctx.Log($"deleted all stateful pods at once: {string.Join(", ", pods)}");
        await Task.Delay(TimeSpan.FromSeconds(10), ct);
        await ctx.WaitRolloutAsync("statefulset/mongo", TimeSpan.FromMinutes(8), ct);
        await ctx.WaitRolloutAsync("statefulset/rabbitmq", TimeSpan.FromMinutes(5), ct);

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(120);
        while (DateTime.UtcNow < deadline)
        {
            var status = await ctx.Api.GetStatusAsync(id, ct);
            if (status?.Status == "READY")
            {
                if (status.Data?.Contains(word) != true)
                {
                    throw new ScenarioFailedException($"request {id} lost its answer after the restart");
                }

                ctx.Evidence($"request {id} completed before the restart is still READY with its answer");
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }

        throw new ScenarioFailedException($"request {id} completed before the restart is no longer available");
    }
}

/// <summary>
/// Task 2, requirement 2.3: a request is acknowledged only after it is replicated to the majority.
/// Both secondaries are frozen (fsyncLock): a correct manager cannot get majority confirmation and must not
/// answer 200; a manager that writes with w:1 accepts the request — data that could be rolled back.
/// </summary>
public sealed class MajorityUnavailable : IScenario
{
    public string Id => "majority_unavailable";

    public string Title => "Большинство реплик MongoDB недоступно: запрос не подтверждается без репликации";

    public async Task RunAsync(CheckContext ctx, CancellationToken ct)
    {
        var primary = await ctx.Mongo.FindPrimaryPodAsync(null, ct) ?? throw new ScenarioFailedException("replica set has no primary");
        var secondaries = ctx.Mongo.Pods.Where(p => p != primary).ToList();
        var locked = new List<string>();
        try
        {
            foreach (var pod in secondaries)
            {
                var result = await ctx.Mongo.FsyncLockAsync(pod, ct);
                if (!result.Ok || result.StdOut.Trim() != "1")
                {
                    throw new ScenarioFailedException(
                        $"cannot freeze {pod} with the root account from crackhash-secrets (MONGO_ROOT_USERNAME/MONGO_ROOT_PASSWORD): {result.Describe()}");
                }

                locked.Add(pod);
            }

            ctx.Log($"secondaries frozen: {string.Join(", ", locked)}; primary {primary} is alone");

            var word = CheckContext.RandomWord(4);
            var id = await ctx.Api.SubmitAsync(CheckContext.Md5(word), 4, TimeSpan.Zero, ct);
            if (id is not null)
            {
                throw new ScenarioFailedException(
                    $"request {id} was acknowledged while no majority could confirm it: the write concern is weaker than majority");
            }

            ctx.Evidence("with the majority unavailable the API did not acknowledge the request (non-2xx or timeout)");
        }
        finally
        {
            foreach (var pod in locked)
            {
                var unlock = await ctx.Mongo.FsyncUnlockAsync(pod, CancellationToken.None);
                ctx.Log($"{pod} unfrozen: {unlock.Describe()}");
            }
        }

        // The system must recover on its own once replication works again.
        var (okId, okWord) = await ctx.SubmitAsync(4, ct, TimeSpan.FromSeconds(120));
        await ctx.ExpectReadyAsync(okId, okWord, ctx.ShortTimeout, ct);
    }
}
