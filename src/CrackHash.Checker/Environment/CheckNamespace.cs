using System.Security.Cryptography;
using System.Text;

namespace CrackHash.Checker.Environment;

/// <summary>
/// The disposable namespace an attempt runs in. Same guard rails as a student namespace (quota, Pod Security
/// "restricted", default-deny networking) plus fresh credentials that exist only for this attempt.
/// </summary>
public static class CheckNamespace
{
    public static string Name(string attemptId) => $"chk-{attemptId}";

    /// <summary>Namespace + RoleBinding that gives the checker `admin` inside it (applied first).</summary>
    public static string Bootstrap(string ns, string student, string attemptId, string checkerNamespace, string checkerServiceAccount) => $"""
        apiVersion: v1
        kind: Namespace
        metadata:
          name: {ns}
          labels:
            crackhash.lab/role: check
            crackhash.lab/student: {student}
            crackhash.lab/attempt: "{attemptId}"
            pod-security.kubernetes.io/enforce: restricted
            pod-security.kubernetes.io/enforce-version: latest
        ---
        apiVersion: rbac.authorization.k8s.io/v1
        kind: RoleBinding
        metadata:
          name: checker-admin
          namespace: {ns}
        roleRef:
          apiGroup: rbac.authorization.k8s.io
          kind: ClusterRole
          name: admin
        subjects:
          - kind: ServiceAccount
            name: {checkerServiceAccount}
            namespace: {checkerNamespace}
        """;

    public static string GuardRails() => """
        apiVersion: v1
        kind: ResourceQuota
        metadata:
          name: check-quota
        spec:
          hard:
            requests.cpu: "3"
            requests.memory: 4Gi
            limits.memory: 8Gi
            pods: "20"
            persistentvolumeclaims: "6"
            requests.storage: 12Gi
            services.loadbalancers: "0"
            services.nodeports: "0"
        ---
        apiVersion: v1
        kind: LimitRange
        metadata:
          name: check-defaults
        spec:
          limits:
            - type: Container
              defaultRequest: { cpu: 50m, memory: 64Mi }
              default: { memory: 256Mi }
              max: { cpu: "2", memory: 2Gi }
        ---
        apiVersion: networking.k8s.io/v1
        kind: NetworkPolicy
        metadata:
          name: default-deny
        spec:
          podSelector: {}
          policyTypes: [Ingress, Egress]
        ---
        apiVersion: networking.k8s.io/v1
        kind: NetworkPolicy
        metadata:
          name: allow-same-namespace
        spec:
          podSelector: {}
          policyTypes: [Ingress, Egress]
          ingress:
            - from: [{ podSelector: {} }]
          egress:
            - to: [{ podSelector: {} }]
        ---
        apiVersion: networking.k8s.io/v1
        kind: NetworkPolicy
        metadata:
          name: allow-dns
        spec:
          podSelector: {}
          policyTypes: [Egress]
          egress:
            - to:
                - namespaceSelector: { matchLabels: { kubernetes.io/metadata.name: kube-system } }
                  podSelector: { matchLabels: { k8s-app: kube-dns } }
              ports:
                - { port: 53, protocol: UDP }
                - { port: 53, protocol: TCP }
        ---
        apiVersion: networking.k8s.io/v1
        kind: NetworkPolicy
        metadata:
          name: allow-from-checker
        spec:
          podSelector: {}
          policyTypes: [Ingress]
          ingress:
            - from:
                - namespaceSelector: { matchLabels: { crackhash.lab/role: checker } }
        """;

    /// <summary>
    /// Fresh random credentials for this attempt only (hex: safe inside URIs). The values are returned as well:
    /// the checker needs the MongoDB root account for the majority-loss drill.
    /// </summary>
    public static (string Yaml, IReadOnlyDictionary<string, string> Values) Secrets()
    {
        static string Hex(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));
        var keyFile = Convert.ToBase64String(RandomNumberGenerator.GetBytes(756));
        var data = new Dictionary<string, string>
        {
            ["RABBIT_PASSWORD"] = Hex(16),
            ["MONGO_ROOT_USERNAME"] = "root",
            ["MONGO_ROOT_PASSWORD"] = Hex(16),
            ["MONGO_APP_PASSWORD"] = Hex(16),
            ["MONGO_KEYFILE"] = keyFile,
        };

        var sb = new StringBuilder("""
            apiVersion: v1
            kind: Secret
            metadata:
              name: crackhash-secrets
            type: Opaque
            stringData:

            """);
        foreach (var (key, value) in data)
        {
            sb.Append("  ").Append(key).Append(": \"").Append(value).Append("\"\n");
        }

        return (sb.ToString(), data);
    }
}
