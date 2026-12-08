using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CrackHash.Checker.Reporting;
using static CrackHash.Checker.Submission.Manifests;

namespace CrackHash.Checker.Submission;

public sealed record ImagePolicy(string RegistryPrefix, string Student, IReadOnlyList<string> InfraImagePatterns, bool AllowAny);

/// <summary>
/// Checks done on rendered manifests before anything is deployed.
/// "Blocking" items stop the attempt (the submission would be unsafe or not checkable);
/// the others are Lab 3 quality requirements that count towards the verdict.
/// </summary>
public static partial class StaticChecks
{
    private static readonly HashSet<string> AllowedKinds = new(StringComparer.Ordinal)
    {
        "Deployment", "StatefulSet", "Service", "ConfigMap", "PodDisruptionBudget", "HorizontalPodAutoscaler", "Job",
    };

    private static readonly Regex SensitiveName = SensitiveNameRegex();
    private static readonly Regex CredentialsInUri = CredentialsInUriRegex();

    public static IReadOnlyList<CheckItem> Run(Manifests manifests, ImagePolicy policy)
    {
        var items = new List<CheckItem>
        {
            AllowedKindsOnly(manifests),
            NoNamespaceOverride(manifests),
            NoExposedServices(manifests),
            NoHostAccess(manifests),
            Images(manifests, policy),
            Contract(manifests),
            Resources(manifests),
            Probes(manifests),
            SecretsFromSecretRefs(manifests),
            MongoReplicaSet(manifests),
            RabbitPersistence(manifests),
            Disruption(manifests),
        };
        return items;
    }

    private static CheckItem AllowedKindsOnly(Manifests m)
    {
        var bad = m.Objects.Where(o => !AllowedKinds.Contains(Kind(o))).Select(Describe).ToList();
        return Item("policy.kinds", "Только объекты рабочей нагрузки (Secrets, RBAC и namespace выдаёт платформа)", bad, blocking: true);
    }

    private static CheckItem NoNamespaceOverride(Manifests m)
    {
        var bad = m.Objects.Where(o => !string.IsNullOrEmpty(Str(o["metadata"]?["namespace"]))).Select(Describe).ToList();
        return Item("policy.namespace", "Объекты не задают metadata.namespace", bad, blocking: true);
    }

    private static CheckItem NoExposedServices(Manifests m)
    {
        var bad = m.OfKind("Service")
            .Where(s => Str(s["spec"]?["type"]) is { } t && t != "ClusterIP")
            .Select(Describe).ToList();
        return Item("policy.services", "Сервисы внутренние (ClusterIP): в интернет ничего не публикуется", bad, blocking: true);
    }

    private static CheckItem NoHostAccess(Manifests m)
    {
        var bad = new List<string>();
        foreach (var workload in m.Objects)
        {
            if (PodSpec(workload) is not { } pod)
            {
                continue;
            }

            if (True(pod["hostNetwork"]) || True(pod["hostPID"]) || True(pod["hostIPC"]))
            {
                bad.Add($"{Describe(workload)}: host namespaces");
            }

            if (Arr(pod["volumes"]).Any(v => v["hostPath"] is not null))
            {
                bad.Add($"{Describe(workload)}: hostPath volume");
            }

            bad.AddRange(Containers(pod)
                .Where(c => True(c.Container["securityContext"]?["privileged"]))
                .Select(c => $"{Describe(workload)}/{Str(c.Container["name"])}: privileged"));
        }

        return Item("policy.host", "Нет доступа к узлу и привилегированных контейнеров", bad, blocking: true);
    }

    private static CheckItem Images(Manifests m, ImagePolicy policy)
    {
        var bad = new List<string>();
        var own = $"{policy.RegistryPrefix.TrimEnd('/')}/{policy.Student}/";
        foreach (var workload in m.Objects)
        {
            if (PodSpec(workload) is not { } pod)
            {
                continue;
            }

            foreach (var (container, _) in Containers(pod))
            {
                var image = Str(container["image"]) ?? string.Empty;
                if (policy.AllowAny || policy.InfraImagePatterns.Any(p => Matches(image, p)))
                {
                    continue;
                }

                if (!image.StartsWith(own, StringComparison.Ordinal))
                {
                    bad.Add($"{Describe(workload)}: {image} is not from {own}*");
                }
                else if (!image.Contains("@sha256:", StringComparison.Ordinal))
                {
                    bad.Add($"{Describe(workload)}: {image} must be pinned by digest (@sha256:...)");
                }
            }
        }

        return Item("policy.images", "Образы приложения — из личных репозиториев студента, закреплены по digest", bad, blocking: true);
    }

    private static CheckItem Contract(Manifests m)
    {
        var missing = new List<string>();
        foreach (var (kind, name) in new[] { ("Deployment", "manager"), ("Deployment", "worker"), ("StatefulSet", "mongo"), ("StatefulSet", "rabbitmq"), ("Service", "manager") })
        {
            if (m.Find(kind, name) is null)
            {
                missing.Add($"{kind}/{name} is missing");
            }
        }

        if (m.Find("Service", "manager") is { } svc && !Arr(svc["spec"]?["ports"]).Any(p => Int(p["port"]) == 8080))
        {
            missing.Add("Service/manager must expose port 8080");
        }

        return Item("contract.objects", "Контракт ЛР 3: manager, worker, mongo, rabbitmq и Service manager:8080", missing, blocking: true);
    }

    private static CheckItem Resources(Manifests m)
    {
        var bad = new List<string>();
        foreach (var workload in m.Objects)
        {
            if (PodSpec(workload) is not { } pod)
            {
                continue;
            }

            foreach (var (container, _) in Containers(pod))
            {
                var resources = container["resources"];
                if (resources?["requests"]?["cpu"] is null || resources["requests"]?["memory"] is null || resources["limits"]?["memory"] is null)
                {
                    bad.Add($"{Describe(workload)}/{Str(container["name"])}: needs requests.cpu, requests.memory and limits.memory");
                }
            }
        }

        return Item("quality.resources", "У каждого контейнера заданы запросы CPU и памяти и лимит памяти", bad);
    }

    private static CheckItem Probes(Manifests m)
    {
        var bad = new List<string>();
        CheckProbes(m.Find("Deployment", "manager"), ["readinessProbe", "livenessProbe"], bad);
        CheckProbes(m.Find("Deployment", "worker"), ["livenessProbe"], bad);
        CheckProbes(m.Find("StatefulSet", "mongo"), ["readinessProbe"], bad);
        CheckProbes(m.Find("StatefulSet", "rabbitmq"), ["readinessProbe"], bad);
        return Item("quality.probes", "Пробы: manager — готовности и живости, worker — живости, mongo и rabbitmq — готовности", bad);
    }

    private static void CheckProbes(JsonObject? workload, string[] probes, List<string> bad)
    {
        if (workload is null || PodSpec(workload) is not { } pod)
        {
            return;
        }

        var main = Arr(pod["containers"]).FirstOrDefault();
        foreach (var probe in probes.Where(p => main?[p] is null))
        {
            bad.Add($"{Describe(workload)}: no {probe}");
        }
    }

    private static CheckItem SecretsFromSecretRefs(Manifests m)
    {
        var bad = new List<string>();
        foreach (var workload in m.Objects)
        {
            if (PodSpec(workload) is not { } pod)
            {
                continue;
            }

            foreach (var (container, _) in Containers(pod))
            {
                foreach (var env in Arr(container["env"]))
                {
                    var name = Str(env["name"]) ?? string.Empty;
                    var value = Str(env["value"]);
                    if (value is null)
                    {
                        continue;
                    }

                    if (SensitiveName.IsMatch(name) || (CredentialsInUri.IsMatch(value) && !value.Contains("$(", StringComparison.Ordinal)))
                    {
                        bad.Add($"{Describe(workload)}/{Str(container["name"])}: {name} has a literal value, use secretKeyRef");
                    }
                }
            }
        }

        foreach (var cm in m.OfKind("ConfigMap"))
        {
            var data = cm["data"]?.AsObject();
            bad.AddRange(data?.Where(kv => SensitiveName.IsMatch(kv.Key)).Select(kv => $"{Describe(cm)}: key {kv.Key} looks like a secret") ?? []);
        }

        return Item("quality.secrets", "Пароли и ключи — только из Secret crackhash-secrets, не литералами", bad);
    }

    private static CheckItem MongoReplicaSet(Manifests m)
    {
        var bad = new List<string>();
        if (m.Find("StatefulSet", "mongo") is { } mongo)
        {
            if ((Int(mongo["spec"]?["replicas"]) ?? 1) < 3)
            {
                bad.Add("StatefulSet/mongo: replicas must be at least 3 (1 primary + 2 secondaries)");
            }

            if (!Arr(mongo["spec"]?["volumeClaimTemplates"]).Any())
            {
                bad.Add("StatefulSet/mongo: data must live on PersistentVolumeClaims (volumeClaimTemplates)");
            }
        }

        return Item("quality.mongo", "MongoDB: replica set из 3 реплик на постоянных томах", bad);
    }

    private static CheckItem RabbitPersistence(Manifests m)
    {
        var bad = new List<string>();
        if (m.Find("StatefulSet", "rabbitmq") is { } rabbit && !Arr(rabbit["spec"]?["volumeClaimTemplates"]).Any())
        {
            bad.Add("StatefulSet/rabbitmq: queues must live on a PersistentVolumeClaim");
        }

        return Item("quality.rabbitmq", "RabbitMQ: данные на постоянном томе", bad);
    }

    private static CheckItem Disruption(Manifests m)
    {
        var bad = new List<string>();
        if (!m.OfKind("PodDisruptionBudget").Any())
        {
            bad.Add("no PodDisruptionBudget: node maintenance may take down the MongoDB majority");
        }

        return Item("advice.pdb", "PodDisruptionBudget защищает большинство реплик", bad, warningOnly: true);
    }

    private static bool Matches(string image, string pattern) =>
        pattern.EndsWith('*') ? image.StartsWith(pattern[..^1], StringComparison.Ordinal) : image == pattern;

    private static CheckItem Item(string id, string title, IReadOnlyCollection<string> problems, bool blocking = false, bool warningOnly = false) =>
        new(id, title,
            problems.Count == 0 ? CheckStatus.Pass : warningOnly ? CheckStatus.Warn : CheckStatus.Fail,
            problems.ToList(),
            blocking);

    [GeneratedRegex("(PASS|PASSWORD|SECRET|TOKEN|PRIVATE|KEYFILE)", RegexOptions.IgnoreCase)]
    private static partial Regex SensitiveNameRegex();

    [GeneratedRegex(@"://[^/\s:@]+:[^@\s]+@")]
    private static partial Regex CredentialsInUriRegex();
}
