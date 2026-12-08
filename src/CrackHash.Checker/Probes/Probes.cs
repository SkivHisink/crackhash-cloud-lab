using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CrackHash.Checker.Infra;

namespace CrackHash.Checker.Probes;

public enum RequestOutcome
{
    ReadyWithWord,
    ReadyWithoutWord,
    Error,
    Timeout,
}

/// <summary>The public API of the submission, exactly as the lab text defines it.</summary>
public sealed class CrackHashApi(HttpClient http)
{
    public sealed record StatusDto(string? Status, List<string>? Data);

    /// <summary>Submits a request; retries while the system is temporarily unavailable (503, connection errors).</summary>
    public async Task<string?> SubmitAsync(string md5, int maxLength, TimeSpan retryFor, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + retryFor;
        do
        {
            try
            {
                using var response = await http.PostAsJsonAsync("/api/hash/crack", new { hash = md5, maxLength }, ct);
                if (response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadFromJsonAsync<JsonObject>(ct);
                    return body?["requestId"]?.GetValue<string>();
                }

                if (response.StatusCode is not (HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout or HttpStatusCode.InternalServerError))
                {
                    return null;
                }
            }
            catch (HttpRequestException)
            {
                // manager not reachable right now
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                // request timeout
            }

            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
        while (DateTime.UtcNow < deadline);

        return null;
    }

    public async Task<StatusDto?> GetStatusAsync(string requestId, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"/api/hash/status?requestId={Uri.EscapeDataString(requestId)}", ct);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<StatusDto>(new JsonSerializerOptions(JsonSerializerDefaults.Web), ct)
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or (TaskCanceledException and not OperationCanceledException { CancellationToken.IsCancellationRequested: true }))
        {
            return null;
        }
    }

    public async Task<(RequestOutcome Outcome, StatusDto? Last)> WaitAsync(string requestId, string expectedWord, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        StatusDto? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = await GetStatusAsync(requestId, ct) ?? last;
            switch (last?.Status)
            {
                case "READY":
                    return (last.Data?.Contains(expectedWord) == true ? RequestOutcome.ReadyWithWord : RequestOutcome.ReadyWithoutWord, last);
                case "ERROR":
                    return (RequestOutcome.Error, last);
            }

            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }

        return (RequestOutcome.Timeout, last);
    }
}

public sealed record QueueState(string Name, long Ready, long Unacked, long Consumers);

/// <summary>
/// Observes RabbitMQ from inside its pod with rabbitmqctl (authoritative counters, independent of the app).
/// Commands run in the container with the RabbitMQ image (never the pod's "default" container, which the
/// submission controls) and on the default virtual host "/", which is part of the Lab 3 contract.
/// </summary>
public sealed class RabbitProbe(Kubectl kubectl, string pod = "rabbitmq-0")
{
    private string? _container;

    private async Task<ProcResult> CtlAsync(string[] args, CancellationToken ct)
    {
        _container ??= await kubectl.FindContainerByImageAsync(pod, "rabbitmq", ct);
        return await kubectl.ExecAsync(pod, _container, ["rabbitmqctl", .. args, "-p", "/"], TimeSpan.FromSeconds(40), ct);
    }

    public async Task<IReadOnlyList<QueueState>?> ListQueuesAsync(CancellationToken ct)
    {
        var result = await CtlAsync(["list_queues", "-q", "--formatter", "json", "name", "messages_ready", "messages_unacknowledged", "consumers"], ct);
        if (!result.Ok)
        {
            return null;
        }

        try
        {
            var json = result.StdOut[result.StdOut.IndexOf('[')..];
            return JsonNode.Parse(json)!.AsArray()
                .OfType<JsonObject>()
                .Select(q => new QueueState(
                    q["name"]!.GetValue<string>(),
                    q["messages_ready"]?.GetValue<long>() ?? 0,
                    q["messages_unacknowledged"]?.GetValue<long>() ?? 0,
                    q["consumers"]?.GetValue<long>() ?? 0))
                .ToList();
        }
        catch (Exception ex) when (ex is JsonException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            return null;
        }
    }

    public static string Format(IEnumerable<QueueState> queues) =>
        string.Join("; ", queues.Select(q => $"{q.Name}: ready={q.Ready} unacked={q.Unacked} consumers={q.Consumers}"));

    /// <summary>
    /// Queues consumed from the given pod IPs. Queue names are up to the student, so the worker queue is
    /// identified by who consumes it: consumer → channel → peer address (channel names look like "10.1.2.3:4567 -> ...").
    /// </summary>
    public async Task<IReadOnlySet<string>> QueuesConsumedFromAsync(IReadOnlyCollection<string> podIps, CancellationToken ct)
    {
        var channels = await CtlAsync(["list_channels", "-q", "--formatter", "json", "pid", "name"], ct);
        var consumers = await CtlAsync(["list_consumers", "-q", "--formatter", "json", "queue_name", "channel_pid"], ct);
        if (!channels.Ok || !consumers.Ok)
        {
            return new HashSet<string>();
        }

        try
        {
            var peerByChannel = ParseArray(channels.StdOut).ToDictionary(
                c => c["pid"]!.ToJsonString(),
                c => (c["name"]?.GetValue<string>() ?? string.Empty).Split(':')[0]);
            return ParseArray(consumers.StdOut)
                .Where(c => peerByChannel.TryGetValue(c["channel_pid"]!.ToJsonString(), out var ip) && podIps.Contains(ip))
                .Select(c => c["queue_name"]!.GetValue<string>())
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException or ArgumentException)
        {
            return new HashSet<string>();
        }
    }

    private static IEnumerable<JsonObject> ParseArray(string output) =>
        JsonNode.Parse(output[output.IndexOf('[')..])!.AsArray().OfType<JsonObject>();
}

/// <summary>
/// Finds the replica set primary by asking each member whether it is the writable primary itself
/// (hello needs no credentials). Another member's view of "who is primary" can be stale and is not trusted.
/// </summary>
public sealed class MongoProbe(Kubectl kubectl, string rootUser, string rootPassword, int members = 3, string statefulSet = "mongo")
{
    private string? _container;

    public IEnumerable<string> Pods => Enumerable.Range(0, members).Select(i => $"{statefulSet}-{i}");

    private async Task<ProcResult> ShellAsync(string pod, string eval, bool asRoot, CancellationToken ct)
    {
        _container ??= await kubectl.FindContainerByImageAsync(pod, "mongo", ct);
        string[] auth = asRoot ? ["-u", rootUser, "-p", rootPassword, "--authenticationDatabase", "admin"] : [];
        return await kubectl.ExecAsync(pod, _container, ["mongosh", "--quiet", .. auth, "--eval", eval], TimeSpan.FromSeconds(40), ct);
    }

    public async Task<string?> FindPrimaryPodAsync(string? excludePod, CancellationToken ct)
    {
        foreach (var pod in Pods.Where(p => p != excludePod))
        {
            var result = await ShellAsync(pod, "db.hello().isWritablePrimary", asRoot: false, ct);
            if (result.Ok && result.StdOut.Trim() == "true")
            {
                return pod;
            }
        }

        return null;
    }

    /// <summary>Freezes a member: it stops applying replication, so it cannot help confirm majority writes.</summary>
    public Task<ProcResult> FsyncLockAsync(string pod, CancellationToken ct) => ShellAsync(pod, "db.fsyncLock().ok", asRoot: true, ct);

    public Task<ProcResult> FsyncUnlockAsync(string pod, CancellationToken ct) => ShellAsync(pod, "db.fsyncUnlock().ok", asRoot: true, ct);
}
