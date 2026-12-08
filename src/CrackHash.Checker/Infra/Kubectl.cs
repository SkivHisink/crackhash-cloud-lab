using System.Text.Json.Nodes;

namespace CrackHash.Checker.Infra;

/// <summary>Thin kubectl wrapper bound to one namespace. In a pod kubectl uses the in-cluster ServiceAccount.</summary>
public sealed class Kubectl(string @namespace, string executable = "kubectl")
{
    public string Namespace { get; } = @namespace;

    public Task<ProcResult> RunAsync(IEnumerable<string> args, string? stdin = null, TimeSpan? timeout = null, CancellationToken ct = default) =>
        Proc.RunAsync(executable, args, stdin, timeout, cancellationToken: ct);

    public Task<ProcResult> RunNsAsync(IEnumerable<string> args, string? stdin = null, TimeSpan? timeout = null, CancellationToken ct = default) =>
        RunAsync(["-n", Namespace, .. args], stdin, timeout, ct);

    public async Task<string> RunNsOkAsync(IEnumerable<string> args, string? stdin = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var result = await RunNsAsync(args, stdin, timeout, ct);
        return result.Ok ? result.StdOut : throw new ProcException($"kubectl {string.Join(' ', args)}: {result.Describe()}");
    }

    /// <summary>Applies YAML (cluster-scoped objects allowed when <paramref name="namespaced"/> is false).</summary>
    public async Task ApplyAsync(string yaml, bool namespaced = true, CancellationToken ct = default)
    {
        string[] args = ["apply", "--server-side", "--force-conflicts", "--field-manager=crackhash-checker", "-f", "-"];
        var result = namespaced ? await RunNsAsync(args, yaml, ct: ct) : await RunAsync(args, yaml, ct: ct);
        if (!result.Ok)
        {
            throw new ProcException($"kubectl apply failed: {result.Describe()}");
        }
    }

    public async Task<JsonNode?> GetJsonAsync(string resource, CancellationToken ct = default)
    {
        var result = await RunNsAsync(["get", resource, "-o", "json"], ct: ct);
        return result.Ok ? JsonNode.Parse(result.StdOut) : null;
    }

    public Task<ProcResult> ExecAsync(string pod, IEnumerable<string> command, TimeSpan? timeout = null, CancellationToken ct = default) =>
        ExecAsync(pod, null, command, timeout, ct);

    /// <summary>Runs a command in an explicit container: the submission must not decide where evidence comes from.</summary>
    public Task<ProcResult> ExecAsync(string pod, string? container, IEnumerable<string> command, TimeSpan? timeout = null, CancellationToken ct = default) =>
        RunNsAsync(container is null ? ["exec", pod, "--", .. command] : ["exec", pod, "-c", container, "--", .. command],
            timeout: timeout ?? TimeSpan.FromSeconds(30), ct: ct);

    /// <summary>Name of the container in <paramref name="pod"/> whose image contains <paramref name="imageKeyword"/>.</summary>
    public async Task<string?> FindContainerByImageAsync(string pod, string imageKeyword, CancellationToken ct = default)
    {
        var json = await GetJsonAsync($"pod/{pod}", ct);
        return json?["spec"]?["containers"]?.AsArray()
            .OfType<JsonObject>()
            .FirstOrDefault(c => c["image"]?.GetValue<string>().Contains(imageKeyword, StringComparison.Ordinal) == true)?["name"]?.GetValue<string>();
    }

    public Task<string> ScaleAsync(string kindAndName, int replicas, CancellationToken ct = default) =>
        RunNsOkAsync(["scale", kindAndName, $"--replicas={replicas}"], ct: ct);

    public Task<ProcResult> RolloutStatusAsync(string kindAndName, TimeSpan timeout, CancellationToken ct = default) =>
        RunNsAsync(["rollout", "status", kindAndName, $"--timeout={(int)timeout.TotalSeconds}s"], timeout: timeout + TimeSpan.FromSeconds(15), ct: ct);

    /// <summary>Abrupt pod loss: no graceful shutdown, like a crashed process or a lost node.</summary>
    public Task<ProcResult> KillPodAsync(string pod, CancellationToken ct = default) =>
        RunNsAsync(["delete", "pod", pod, "--grace-period=0", "--force", "--wait=false"], ct: ct);

    public Task<ProcResult> DeletePodAsync(string pod, CancellationToken ct = default) =>
        RunNsAsync(["delete", "pod", pod, "--wait=true", "--timeout=90s"], timeout: TimeSpan.FromSeconds(120), ct: ct);

    public async Task<int> GetReplicasAsync(string kindAndName, CancellationToken ct = default)
    {
        var json = await GetJsonAsync(kindAndName, ct);
        return json?["spec"]?["replicas"]?.GetValue<int>() ?? 1;
    }

    public async Task<IReadOnlyList<string>> GetPodNamesAsync(string labelSelector, bool runningOnly, CancellationToken ct = default)
    {
        var result = await RunNsAsync(["get", "pods", "-l", labelSelector, "-o", "json"], ct: ct);
        if (!result.Ok)
        {
            return [];
        }

        var items = JsonNode.Parse(result.StdOut)?["items"]?.AsArray() ?? [];
        return items
            .Where(p => p is not null)
            .Where(p => !runningOnly || (p!["status"]?["phase"]?.GetValue<string>() == "Running" && p["metadata"]?["deletionTimestamp"] is null))
            .Select(p => p!["metadata"]!["name"]!.GetValue<string>())
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Label selector of a workload, e.g. "app.kubernetes.io/name=worker".</summary>
    public async Task<string> GetSelectorAsync(string kindAndName, CancellationToken ct = default)
    {
        var json = await GetJsonAsync(kindAndName, ct) ?? throw new ProcException($"{kindAndName} not found");
        var labels = json["spec"]?["selector"]?["matchLabels"]?.AsObject()
            ?? throw new ProcException($"{kindAndName} has no matchLabels selector");
        return string.Join(',', labels.Select(kv => $"{kv.Key}={kv.Value}"));
    }
}
