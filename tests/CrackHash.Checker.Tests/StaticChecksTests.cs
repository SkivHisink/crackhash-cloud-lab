using CrackHash.Checker.Reporting;
using CrackHash.Checker.Submission;

namespace CrackHash.Checker.Tests;

public class StaticChecksTests
{
    private const string Registry = "cr.yandex/crp123";
    private const string Digest = "@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly ImagePolicy Policy = new(Registry, "s01", ["mongo:8.0", "rabbitmq:4.1-management"], AllowAny: false);

    /// <summary>The reference Lab 3 manifests from deploy/k8s/base with images pinned like a real submission.</summary>
    private static string ReferenceYaml()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "CrackHash.slnx")))
        {
            root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("repository root not found");
        }

        var dir = Path.Combine(root, "deploy", "k8s", "base");
        var yaml = string.Join("\n---\n", new[] { "mongo.yaml", "rabbitmq.yaml", "apps.yaml" }.Select(f => File.ReadAllText(Path.Combine(dir, f))));
        return yaml
            .Replace("image: crackhash-manager", $"image: {Registry}/s01/manager{Digest}")
            .Replace("image: crackhash-worker", $"image: {Registry}/s01/worker{Digest}");
    }

    private static IReadOnlyList<CheckItem> Run(string yaml) => StaticChecks.Run(Manifests.Parse(yaml), Policy);

    private static CheckItem Get(IReadOnlyList<CheckItem> items, string id) => items.Single(i => i.Id == id);

    [Fact]
    public void ReferenceDeployment_PassesEverything()
    {
        var items = Run(ReferenceYaml());

        Assert.All(items, i => Assert.True(i.Status == CheckStatus.Pass, $"{i.Id}: {string.Join("; ", i.Problems)}"));
    }

    [Fact]
    public void Secret_IsRejectedBeforeDeployment()
    {
        var yaml = ReferenceYaml() + "\n---\napiVersion: v1\nkind: Secret\nmetadata:\n  name: crackhash-secrets\nstringData:\n  RABBIT_PASSWORD: x\n";

        var item = Get(Run(yaml), "policy.kinds");

        Assert.Equal(CheckStatus.Fail, item.Status);
        Assert.True(item.Blocking);
    }

    [Fact]
    public void LoadBalancerService_IsRejected()
    {
        var yaml = ReferenceYaml().Replace("  name: manager\n  labels: { app.kubernetes.io/name: manager }\nspec:\n  selector", "  name: manager\n  labels: { app.kubernetes.io/name: manager }\nspec:\n  type: LoadBalancer\n  selector");

        Assert.Equal(CheckStatus.Fail, Get(Run(yaml), "policy.services").Status);
    }

    [Fact]
    public void ForeignOrMutableImages_AreRejected()
    {
        var foreign = ReferenceYaml().Replace($"{Registry}/s01/worker{Digest}", $"{Registry}/s02/worker{Digest}");
        var mutable = ReferenceYaml().Replace($"{Registry}/s01/worker{Digest}", $"{Registry}/s01/worker:latest");

        Assert.Contains(Get(Run(foreign), "policy.images").Problems, p => p.Contains("not from", StringComparison.Ordinal));
        Assert.Contains(Get(Run(mutable), "policy.images").Problems, p => p.Contains("digest", StringComparison.Ordinal));
    }

    [Fact]
    public void LiteralPassword_IsReported()
    {
        var yaml = ReferenceYaml().Replace(
            "            - name: Rabbit__Password\n              valueFrom: { secretKeyRef: { name: crackhash-secrets, key: RABBIT_PASSWORD } }\n            - name: MONGO_APP_PASSWORD",
            "            - name: Rabbit__Password\n              value: hunter2\n            - name: MONGO_APP_PASSWORD");

        var item = Get(Run(yaml), "quality.secrets");

        Assert.Equal(CheckStatus.Fail, item.Status);
        Assert.Contains(item.Problems, p => p.Contains("Rabbit__Password", StringComparison.Ordinal));
    }

    [Fact]
    public void CredentialsInConnectionString_AreReported()
    {
        var yaml = ReferenceYaml().Replace("mongodb://crackhash:$(MONGO_APP_PASSWORD)@", "mongodb://crackhash:plaintext@");

        Assert.Equal(CheckStatus.Fail, Get(Run(yaml), "quality.secrets").Status);
    }

    [Fact]
    public void MissingContractObjects_BlockTheAttempt()
    {
        var yaml = ReferenceYaml().Replace("kind: StatefulSet\nmetadata:\n  name: rabbitmq", "kind: StatefulSet\nmetadata:\n  name: broker");

        var item = Get(Run(yaml), "contract.objects");

        Assert.Equal(CheckStatus.Fail, item.Status);
        Assert.True(item.Blocking);
        Assert.Contains(item.Problems, p => p.Contains("StatefulSet/rabbitmq", StringComparison.Ordinal));
    }

    [Fact]
    public void SingleMongoWithoutVolumes_IsReported()
    {
        var yaml = ReferenceYaml().Replace("  serviceName: mongo\n  replicas: 3", "  serviceName: mongo\n  replicas: 1");

        Assert.Contains(Get(Run(yaml), "quality.mongo").Problems, p => p.Contains("at least 3", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingProbesAndResources_AreReported()
    {
        var yaml = ReferenceYaml()
            .Replace("          readinessProbe: # not ready without a reachable MongoDB primary", "          x-removed-readiness: # removed")
            .Replace("            requests: { cpu: 250m, memory: 96Mi } # 3 workers + the rest fit the 2-CPU student quota\n", string.Empty);

        Assert.Contains(Get(Run(yaml), "quality.probes").Problems, p => p.Contains("readinessProbe", StringComparison.Ordinal));
        Assert.Contains(Get(Run(yaml), "quality.resources").Problems, p => p.Contains("worker", StringComparison.Ordinal));
    }

    [Fact]
    public void HostAccess_IsRejected()
    {
        var yaml = ReferenceYaml().Replace("      terminationGracePeriodSeconds: 10\n", "      terminationGracePeriodSeconds: 10\n      hostNetwork: true\n");

        Assert.Equal(CheckStatus.Fail, Get(Run(yaml), "policy.host").Status);
    }
}
