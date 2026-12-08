using CrackHash.Checker;
using CrackHash.Checker.Reporting;

// Usage (inside the cluster, see deploy/checker):
//   crackhash-checker --student s07 --repo https://... --commit <sha> [--path deploy/k8s/overlays/submission]
//                     [--scenarios manager_down,worker_killed] [--keep-namespace] [--allow-any-images]
var args_ = ParseArgs(args);
if (args_.ContainsKey("janitor"))
{
    var hours = double.TryParse(args_.GetValueOrDefault("max-age-hours"), System.Globalization.CultureInfo.InvariantCulture, out var h) ? h : 3;
    return await Janitor.RunAsync(TimeSpan.FromHours(hours), CancellationToken.None);
}

if (!args_.TryGetValue("student", out var student) || !System.Text.RegularExpressions.Regex.IsMatch(student, "^s[0-9]{2}$|^reference$"))
{
    Console.Error.WriteLine("--student <sNN> is required (pseudonym, e.g. s07)");
    return 2;
}

var attemptId = args_.GetValueOrDefault("attempt") ?? $"{student}-{DateTime.UtcNow:MMddHHmm}-{Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(2))}";
var options = new CheckOptions
{
    Student = student,
    AttemptId = attemptId,
    Repository = args_.GetValueOrDefault("repo"),
    Commit = args_.GetValueOrDefault("commit"),
    Path = args_.GetValueOrDefault("path") ?? "deploy/k8s/overlays/submission",
    RegistryPrefix = args_.GetValueOrDefault("registry-prefix") ?? Environment.GetEnvironmentVariable("REGISTRY_PREFIX") ?? string.Empty,
    InfraImages = BuildInfraImages(args_.GetValueOrDefault("registry-prefix") ?? Environment.GetEnvironmentVariable("REGISTRY_PREFIX")),
    AllowAnyImages = args_.ContainsKey("allow-any-images"),
    KeepNamespace = args_.ContainsKey("keep-namespace"),
    Scenarios = (args_.GetValueOrDefault("scenarios") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
};

if (options.Repository is not null && options.Commit is null)
{
    Console.Error.WriteLine("--commit is required with --repo: a check is always tied to an immutable version");
    return 2;
}

using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(150));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

Console.WriteLine($"CrackHash checker {CheckRunner.Version}: student {options.Student}, attempt {attemptId}");
var report = await new CheckRunner(options).RunAsync(cts.Token);

Console.WriteLine();
Console.WriteLine(ReportRenderer.ToText(report));

if (S3ReportStore.FromEnvironment() is { } store)
{
    try
    {
        var url = await store.UploadAsync(report, CancellationToken.None);
        Console.WriteLine($"Report: {url}");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Report upload failed: {ex.Message}");
    }
}
else
{
    var file = Path.Combine(Path.GetTempPath(), $"crackhash-report-{attemptId}.json");
    await File.WriteAllTextAsync(file, ReportRenderer.ToJson(report));
    Console.WriteLine($"Report (no S3 configured): {file}");
}

return report.Verdict switch
{
    CheckStatus.Pass => 0,
    CheckStatus.InfraError => 3,
    _ => 1,
};

// Official MongoDB/RabbitMQ images, or their copies in the course registry mirror (cr.yandex/<id>/mirror/...).
static IReadOnlyList<string> BuildInfraImages(string? registryPrefix)
{
    List<string> images = ["mongo:*", "rabbitmq:*", "docker.io/library/mongo:*", "docker.io/library/rabbitmq:*"];
    if (!string.IsNullOrEmpty(registryPrefix))
    {
        images.Add($"{registryPrefix.TrimEnd('/')}/mirror/*");
    }

    return images;
}

static Dictionary<string, string> ParseArgs(string[] argv)
{
    var result = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var i = 0; i < argv.Length; i++)
    {
        if (!argv[i].StartsWith("--", StringComparison.Ordinal))
        {
            continue;
        }

        var key = argv[i][2..];
        var hasValue = i + 1 < argv.Length && !argv[i + 1].StartsWith("--", StringComparison.Ordinal);
        result[key] = hasValue ? argv[++i] : "true";
    }

    return result;
}
