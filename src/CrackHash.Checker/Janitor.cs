using System.Text.Json.Nodes;
using CrackHash.Checker.Infra;

namespace CrackHash.Checker;

/// <summary>
/// Safety net for the grant: a checker that was OOM-killed or evicted never reaches its cleanup, so a CronJob
/// deletes check namespaces (with their volumes) older than the longest possible attempt.
/// </summary>
public static class Janitor
{
    public static async Task<int> RunAsync(TimeSpan maxAge, CancellationToken ct)
    {
        var kubectl = new Kubectl(string.Empty);
        var list = await kubectl.RunAsync(["get", "namespaces", "-l", "crackhash.lab/role=check", "-o", "json"], ct: ct);
        if (!list.Ok)
        {
            Console.Error.WriteLine($"cannot list check namespaces: {list.Describe()}");
            return 3;
        }

        var deleted = 0;
        foreach (var ns in JsonNode.Parse(list.StdOut)?["items"]?.AsArray().OfType<JsonObject>() ?? [])
        {
            var name = ns["metadata"]!["name"]!.GetValue<string>();
            var created = DateTimeOffset.Parse(ns["metadata"]!["creationTimestamp"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
            var age = DateTimeOffset.UtcNow - created;
            if (age < maxAge || !name.StartsWith("chk-", StringComparison.Ordinal))
            {
                continue;
            }

            var result = await kubectl.RunAsync(["delete", "namespace", name, "--wait=false"], ct: ct);
            Console.WriteLine($"{name} (age {age.TotalHours:F1}h): {result.Describe()}");
            deleted++;
        }

        Console.WriteLine($"janitor: {deleted} stale check namespace(s) deleted");
        return 0;
    }
}
