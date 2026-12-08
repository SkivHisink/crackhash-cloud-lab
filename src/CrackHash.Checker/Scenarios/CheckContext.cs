using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CrackHash.Checker.Infra;
using CrackHash.Checker.Probes;
using CrackHash.Checker.Reporting;

namespace CrackHash.Checker.Scenarios;

/// <summary>Everything a scenario needs: the API, observers, failure injection helpers and the evidence log.</summary>
public sealed class CheckContext(Kubectl kubectl, CrackHashApi api, RabbitProbe rabbit, MongoProbe mongo, Stopwatch clock)
{
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

    public Kubectl Kubectl { get; } = kubectl;

    public CrackHashApi Api { get; } = api;

    public RabbitProbe Rabbit { get; } = rabbit;

    public MongoProbe Mongo { get; } = mongo;

    public Calibration Calibration { get; set; } = new(0, 0, 6, 300, 900);

    public ScenarioResult? Current { get; set; }

    /// <summary>A READY request from the smoke test, reused by the persistence scenario.</summary>
    public (string RequestId, string Word)? CompletedRequest { get; set; }

    /// <summary>Queues the worker pods consume (tasks); empty if not identified — then any queue counts.</summary>
    public IReadOnlySet<string> WorkerQueues { get; set; } = new HashSet<string>();

    public bool WorkersHoldTasks(IEnumerable<QueueState> queues) =>
        queues.Any(q => q.Unacked > 0 && (WorkerQueues.Count == 0 || WorkerQueues.Contains(q.Name)));

    /// <summary>Identifies the worker queues by matching consumer addresses with worker pod IPs.</summary>
    public async Task IdentifyWorkerQueuesAsync(CancellationToken ct)
    {
        var selector = await Kubectl.GetSelectorAsync("deployment/worker", ct);
        var ips = await Kubectl.RunNsAsync(["get", "pods", "-l", selector, "-o", "jsonpath={.items[*].status.podIP}"], ct: ct);
        var podIps = ips.StdOut.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        WorkerQueues = await Rabbit.QueuesConsumedFromAsync(podIps, ct);
        Log(WorkerQueues.Count > 0
            ? $"worker queue(s): {string.Join(", ", WorkerQueues)}"
            : "worker queue not identified; any queue with unacknowledged deliveries counts as busy");
    }

    public TimeSpan LongTimeout => TimeSpan.FromSeconds(Calibration.LongTimeoutSeconds);

    public TimeSpan ShortTimeout => TimeSpan.FromSeconds(Math.Max(180, Calibration.Length5Seconds * 4 + 120));

    /// <summary>Fresh synthetic input for every request: answers cannot be precomputed or replayed.</summary>
    public static string RandomWord(int length)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return new string(chars);
    }

    public static string Md5(string word) => Convert.ToHexStringLower(MD5.HashData(Encoding.ASCII.GetBytes(word)));

    public void Log(string message)
    {
        var at = Math.Round(clock.Elapsed.TotalSeconds, 1);
        Current?.Timeline.Add(new TimelineEntry(at, message));
        Console.WriteLine($"[{at,7:F1}s] {(Current is null ? string.Empty : $"{Current.Id}: ")}{message}");
    }

    public void Evidence(string message)
    {
        Current?.Evidence.Add(message);
        Log($"EVIDENCE {message}");
    }

    public async Task<(string Id, string Word)> SubmitAsync(int length, CancellationToken ct, TimeSpan? retryFor = null)
    {
        var word = RandomWord(length);
        var id = await Api.SubmitAsync(Md5(word), length, retryFor ?? TimeSpan.FromSeconds(60), ct)
            ?? throw new ScenarioFailedException($"POST /api/hash/crack (maxLength {length}) was not accepted");
        Log($"submitted request {id} (maxLength {length})");
        return (id, word);
    }

    public async Task ExpectReadyAsync(string id, string word, TimeSpan timeout, CancellationToken ct)
    {
        var started = clock.Elapsed;
        var (outcome, last) = await Api.WaitAsync(id, word, timeout, ct);
        var took = (clock.Elapsed - started).TotalSeconds;
        switch (outcome)
        {
            case RequestOutcome.ReadyWithWord:
                Evidence($"request {id} READY with the correct answer after {took:F0}s");
                return;
            case RequestOutcome.ReadyWithoutWord:
                throw new ScenarioFailedException($"request {id} is READY but the answer is missing: data={Join(last?.Data)}");
            case RequestOutcome.Error:
                throw new ScenarioFailedException($"request {id} ended in ERROR (data={Join(last?.Data)})");
            default:
                throw new ScenarioFailedException($"request {id} not READY within {timeout.TotalSeconds:F0}s (last status: {last?.Status ?? "unavailable"}) — work was lost or the system did not recover");
        }
    }

    /// <summary>Waits until RabbitMQ shows deliveries in flight, i.e. workers are actually processing.</summary>
    public async Task<bool> WaitWorkersBusyAsync(TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var queues = await Rabbit.ListQueuesAsync(ct);
            if (queues is not null && WorkersHoldTasks(queues))
            {
                Log($"workers are busy: {RabbitProbe.Format(queues)}");
                return true;
            }

            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }

        Log("no unacknowledged deliveries seen (tasks may be auto-acknowledged)");
        return false;
    }

    public async Task<IReadOnlyList<QueueState>> QueuesAsync(CancellationToken ct, TimeSpan? retryFor = null)
    {
        var deadline = DateTime.UtcNow + (retryFor ?? TimeSpan.FromSeconds(60));
        do
        {
            if (await Rabbit.ListQueuesAsync(ct) is { } queues)
            {
                return queues;
            }

            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
        while (DateTime.UtcNow < deadline);

        throw new InfraException("rabbitmqctl in rabbitmq-0 did not answer");
    }

    public async Task WaitRolloutAsync(string kindAndName, TimeSpan timeout, CancellationToken ct)
    {
        var result = await Kubectl.RolloutStatusAsync(kindAndName, timeout, ct);
        if (!result.Ok)
        {
            // rollout status repeats "Waiting for N pods..." every poll; the last line and the pod states say more.
            var lastLine = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim();
            throw new ScenarioFailedException(
                $"{kindAndName} did not become ready within {timeout.TotalSeconds:F0}s: {result.StdErr.Trim()} {lastLine}".TrimEnd()
                + await DiagnoseAsync(kindAndName, ct));
        }
    }

    /// <summary>Why a workload is not ready, for the report: pod states and the latest warning events.</summary>
    private async Task<string> DiagnoseAsync(string kindAndName, CancellationToken ct)
    {
        static IEnumerable<string> Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => string.Join(' ', l.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        try
        {
            var selector = await Kubectl.GetSelectorAsync(kindAndName, ct);
            var pods = await Kubectl.RunNsAsync(["get", "pods", "-l", selector, "--no-headers", "-o",
                "custom-columns=POD:.metadata.name,PHASE:.status.phase,READY:.status.containerStatuses[*].ready,RESTARTS:.status.containerStatuses[*].restartCount,WAITING:.status.containerStatuses[*].state.waiting.reason"], ct: ct);
            var events = await Kubectl.RunNsAsync(["get", "events", "--field-selector", "type=Warning", "--sort-by=.lastTimestamp", "--no-headers", "-o",
                "custom-columns=OBJ:.involvedObject.name,REASON:.reason,MSG:.message"], ct: ct);
            return $" | pods: {string.Join("; ", Lines(pods.StdOut))} | recent warnings: {string.Join("; ", Lines(events.StdOut).TakeLast(5))}";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return string.Empty; // diagnostics must never mask the actual failure
        }
    }

    public async Task WaitNoPodsAsync(string kindAndName, TimeSpan timeout, CancellationToken ct)
    {
        var selector = await Kubectl.GetSelectorAsync(kindAndName, ct);
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var result = await Kubectl.RunNsAsync(["get", "pods", "-l", selector, "-o", "name"], ct: ct);
            if (result.Ok && string.IsNullOrWhiteSpace(result.StdOut))
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }

        throw new InfraException($"pods of {kindAndName} did not terminate within {timeout.TotalSeconds:F0}s");
    }

    /// <summary>An HPA would undo "scale to zero": remove it for the duration of the scenario and restore it afterwards.</summary>
    public async Task<IAsyncDisposable> SuspendAutoscalingAsync(string deployment, CancellationToken ct)
    {
        var list = await Kubectl.GetJsonAsync("hpa", ct);
        var hpas = list?["items"]?.AsArray().OfType<JsonObject>()
            .Where(h => h["spec"]?["scaleTargetRef"]?["name"]?.GetValue<string>() == deployment)
            .ToList() ?? [];

        foreach (var hpa in hpas)
        {
            var name = hpa["metadata"]!["name"]!.GetValue<string>();
            await Kubectl.RunNsOkAsync(["delete", "hpa", name], ct: ct);
            Log($"autoscaler {name} suspended");
        }

        return new Restore(async () =>
        {
            foreach (var hpa in hpas)
            {
                var clean = new JsonObject
                {
                    ["apiVersion"] = hpa["apiVersion"]?.DeepClone(),
                    ["kind"] = "HorizontalPodAutoscaler",
                    ["metadata"] = new JsonObject { ["name"] = hpa["metadata"]!["name"]!.DeepClone(), ["labels"] = hpa["metadata"]?["labels"]?.DeepClone() },
                    ["spec"] = hpa["spec"]!.DeepClone(),
                };
                await Kubectl.ApplyAsync(clean.ToJsonString(), ct: CancellationToken.None);
                Log($"autoscaler {hpa["metadata"]!["name"]} restored");
            }
        });
    }

    private static string Join(IEnumerable<string>? data) => data is null ? "null" : $"[{string.Join(", ", data)}]";

    private sealed class Restore(Func<Task> action) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await action();
    }
}

/// <summary>The submission misbehaved: the scenario fails.</summary>
public sealed class ScenarioFailedException(string message) : Exception(message);

/// <summary>The platform misbehaved: the attempt may be repeated.</summary>
public sealed class InfraException(string message) : Exception(message);
