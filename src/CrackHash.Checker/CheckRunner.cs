using System.Diagnostics;
using CrackHash.Checker.Environment;
using CrackHash.Checker.Infra;
using CrackHash.Checker.Probes;
using CrackHash.Checker.Reporting;
using CrackHash.Checker.Scenarios;
using CrackHash.Checker.Submission;

namespace CrackHash.Checker;

public sealed class CheckOptions
{
    public required string Student { get; init; }

    public required string AttemptId { get; init; }

    public string? Repository { get; init; }

    public string? Commit { get; init; }

    /// <summary>Kustomize directory inside the repository (or a local directory when no repository is given).</summary>
    public string Path { get; init; } = "deploy/k8s/overlays/submission";

    public string RegistryPrefix { get; init; } = string.Empty;

    public IReadOnlyList<string> InfraImages { get; init; } = ["mongo:8.0", "rabbitmq:4.1-management", "mongo:*", "rabbitmq:*"];

    public bool AllowAnyImages { get; init; }

    public IReadOnlyCollection<string> Scenarios { get; init; } = [];

    public bool KeepNamespace { get; init; }

    public string CheckerNamespace { get; init; } = "crackhash-checker";

    public string CheckerServiceAccount { get; init; } = "checker";

    public TimeSpan DeployTimeout { get; init; } = TimeSpan.FromMinutes(8);
}

/// <summary>One attempt: fetch → validate → deploy into a fresh namespace → scenarios → report → cleanup.</summary>
public sealed class CheckRunner(CheckOptions options)
{
    public static string Version { get; } = typeof(CheckRunner).Assembly.GetName().Version?.ToString(3) ?? "dev";

    public async Task<CheckReport> RunAsync(CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var ns = CheckNamespace.Name(options.AttemptId);
        var report = new CheckReport
        {
            AttemptId = options.AttemptId,
            Student = options.Student,
            CheckerVersion = Version,
            StartedAt = DateTimeOffset.UtcNow,
            Namespace = ns,
            PolicyRelaxed = options.AllowAnyImages,
            Submission = new SubmissionInfo { Repository = options.Repository, Commit = options.Commit, Path = options.Path },
        };

        var kubectl = new Kubectl(ns);
        var namespaceCreated = false;
        try
        {
            var yaml = await RenderSubmissionAsync(ct);
            var manifests = Manifests.Parse(yaml);
            report.Submission.Images.AddRange(manifests.Objects
                .Select(Manifests.PodSpec).OfType<System.Text.Json.Nodes.JsonObject>()
                .SelectMany(Manifests.Containers)
                .Select(c => Manifests.Str(c.Container["image"]) ?? "?")
                .Distinct());

            var policy = new ImagePolicy(options.RegistryPrefix, options.Student, options.InfraImages, options.AllowAnyImages);
            report.StaticChecks.AddRange(StaticChecks.Run(manifests, policy));
            var blocking = report.StaticChecks.Where(c => c.Blocking && c.Status == CheckStatus.Fail).ToList();
            if (blocking.Count > 0)
            {
                report.Error = $"Submission rejected before deployment: {string.Join("; ", blocking.Select(b => b.Title))}";
                return report;
            }

            Console.WriteLine($"Creating namespace {ns}");
            namespaceCreated = true; // set first: a partially failed bootstrap must still be cleaned up
            await kubectl.ApplyAsync(CheckNamespace.Bootstrap(ns, options.Student, options.AttemptId, options.CheckerNamespace, options.CheckerServiceAccount), namespaced: false, ct);
            await kubectl.ApplyAsync(CheckNamespace.GuardRails(), ct: ct);
            var (secretsYaml, secrets) = CheckNamespace.Secrets();
            await kubectl.ApplyAsync(secretsYaml, ct: ct);
            await kubectl.ApplyAsync(yaml, ct: ct);

            foreach (var workload in new[] { "statefulset/mongo", "statefulset/rabbitmq", "deployment/manager", "deployment/worker" })
            {
                var rollout = await kubectl.RolloutStatusAsync(workload, options.DeployTimeout, ct);
                if (!rollout.Ok)
                {
                    report.Error = $"{workload} did not become ready in {options.DeployTimeout.TotalMinutes:F0} min: {rollout.Describe()} {await DescribeProblemsAsync(kubectl, ct)}";
                    return report;
                }
            }

            // No redirects: a submission must not be able to point the checker (and its network access) at another tenant.
            using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
            {
                BaseAddress = new Uri($"http://manager.{ns}.svc.cluster.local:8080"),
                Timeout = TimeSpan.FromSeconds(30),
            };
            var mongo = new MongoProbe(kubectl, secrets["MONGO_ROOT_USERNAME"], secrets["MONGO_ROOT_PASSWORD"]);
            var ctx = new CheckContext(kubectl, new CrackHashApi(http), new RabbitProbe(kubectl), mongo, clock);
            foreach (var scenario in ScenarioCatalog.Select(options.Scenarios))
            {
                var result = new ScenarioResult { Id = scenario.Id, Title = scenario.Title };
                report.Scenarios.Add(result);
                if (report.Scenarios.FirstOrDefault(s => s.Id == "smoke") is { Status: not CheckStatus.Pass } smoke && smoke != result)
                {
                    result.Status = CheckStatus.Skipped;
                    result.Reason = "baseline (smoke) failed";
                    continue;
                }

                ctx.Current = result;
                var started = clock.Elapsed;
                try
                {
                    // Each scenario starts from a healthy system, so one failure does not cascade into the next.
                    if (scenario is not Smoke)
                    {
                        await StabilizeAsync(kubectl, ct);
                    }

                    await scenario.RunAsync(ctx, ct);
                    result.Status = CheckStatus.Pass;
                }
                catch (ScenarioFailedException ex)
                {
                    result.Status = CheckStatus.Fail;
                    result.Reason = ex.Message;
                }
                catch (InfraException ex)
                {
                    result.Status = CheckStatus.InfraError;
                    result.Reason = ex.Message;
                }
                catch (Exception ex) when (ex is ProcException or HttpRequestException)
                {
                    result.Status = CheckStatus.InfraError;
                    result.Reason = ex.Message;
                }
                finally
                {
                    result.DurationSeconds = Math.Round((clock.Elapsed - started).TotalSeconds);
                    ctx.Log($"=> {result.Status}{(result.Reason is null ? string.Empty : $": {result.Reason}")}");
                    ctx.Current = null;
                }

                if (ctx.Calibration is { } calibration && scenario is Smoke)
                {
                    report.Calibration = calibration;
                }
            }
        }
        catch (Exception ex) when (ex is ProcException or InvalidDataException or YamlDotNet.Core.YamlException)
        {
            report.Error = ex.Message;
        }
        finally
        {
            report.FinishedAt = DateTimeOffset.UtcNow;
            if (namespaceCreated && !options.KeepNamespace)
            {
                Console.WriteLine($"Deleting namespace {ns} (volumes are released with it)");
                var deleted = await kubectl.RunAsync(["delete", "namespace", ns, "--wait=false"], ct: CancellationToken.None);
                Console.WriteLine(deleted.Describe());
            }
        }

        return report;
    }

    private async Task<string> RenderSubmissionAsync(CancellationToken ct)
    {
        var directory = options.Path;
        if (options.Repository is not null)
        {
            var workdir = Directory.CreateTempSubdirectory("submission-").FullName;
            Console.WriteLine($"Fetching {options.Repository} @ {options.Commit}");
            await RunGitAsync(["init", "--quiet", workdir], null, ct);
            await RunGitAsync(["remote", "add", "origin", options.Repository], workdir, ct);
            await RunGitAsync(["fetch", "--quiet", "--depth=1", "origin", options.Commit ?? "HEAD"], workdir, ct);
            await RunGitAsync(["checkout", "--quiet", "FETCH_HEAD"], workdir, ct);
            directory = System.IO.Path.Combine(workdir, options.Path);
        }

        if (File.Exists(directory))
        {
            return await File.ReadAllTextAsync(directory, ct); // already rendered manifests (local development)
        }

        var rendered = await Proc.RunAsync("kubectl", ["kustomize", directory], cancellationToken: ct);
        return rendered.Ok ? rendered.StdOut : throw new ProcException($"kustomize build of {options.Path} failed: {rendered.Describe()}");
    }

    private static async Task RunGitAsync(string[] args, string? workdir, CancellationToken ct)
    {
        var result = await Proc.RunAsync("git", args, timeout: TimeSpan.FromMinutes(2), workingDirectory: workdir, cancellationToken: ct);
        if (!result.Ok)
        {
            throw new ProcException($"git {args[0]} failed: {result.Describe()}");
        }
    }

    private static async Task StabilizeAsync(Kubectl kubectl, CancellationToken ct)
    {
        foreach (var workload in new[] { "statefulset/mongo", "statefulset/rabbitmq", "deployment/manager", "deployment/worker" })
        {
            var rollout = await kubectl.RolloutStatusAsync(workload, TimeSpan.FromMinutes(5), ct);
            if (!rollout.Ok)
            {
                throw new ScenarioFailedException(
                    $"the system did not return to a healthy state after the previous scenario: {workload} is not ready ({rollout.Describe()}) {await DescribeProblemsAsync(kubectl, ct)}");
            }
        }
    }

    private static async Task<string> DescribeProblemsAsync(Kubectl kubectl, CancellationToken ct)
    {
        var events = await kubectl.RunNsAsync(["get", "events", "--field-selector", "type=Warning", "-o", "custom-columns=OBJ:.involvedObject.name,REASON:.reason,MSG:.message", "--no-headers"], ct: ct);
        var lines = events.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(5);
        return string.Join(" | ", lines);
    }
}
