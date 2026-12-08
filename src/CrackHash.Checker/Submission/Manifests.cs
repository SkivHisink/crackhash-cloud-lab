using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace CrackHash.Checker.Submission;

/// <summary>Rendered Kubernetes objects of a submission, as JSON trees.</summary>
public sealed class Manifests
{
    private Manifests(IReadOnlyList<JsonObject> objects) => Objects = objects;

    public IReadOnlyList<JsonObject> Objects { get; }

    public static Manifests Parse(string yaml)
    {
        var deserializer = new DeserializerBuilder().Build();
        var toJson = new SerializerBuilder().JsonCompatible().Build();
        var objects = new List<JsonObject>();

        var parser = new Parser(new StringReader(yaml));
        parser.Consume<StreamStart>();
        while (parser.Accept<DocumentStart>(out _))
        {
            var document = deserializer.Deserialize(parser);
            if (document is null)
            {
                continue;
            }

            if (JsonNode.Parse(toJson.Serialize(document)) is JsonObject obj)
            {
                objects.Add(obj);
            }
        }

        return new Manifests(objects);
    }

    public IEnumerable<JsonObject> OfKind(string kind) => Objects.Where(o => Kind(o) == kind);

    public JsonObject? Find(string kind, string name) => OfKind(kind).FirstOrDefault(o => Name(o) == name);

    public static string Kind(JsonObject o) => Str(o["kind"]) ?? string.Empty;

    public static string Name(JsonObject o) => Str(o["metadata"]?["name"]) ?? string.Empty;

    public static string Describe(JsonObject o) => $"{Kind(o)}/{Name(o)}";

    /// <summary>Pod template of a workload (Deployment, StatefulSet, Job), or null.</summary>
    public static JsonObject? PodSpec(JsonObject o) => o["spec"]?["template"]?["spec"] as JsonObject;

    public static IEnumerable<(JsonObject Container, bool Init)> Containers(JsonObject podSpec) =>
        Arr(podSpec["containers"]).Select(c => (c, false)).Concat(Arr(podSpec["initContainers"]).Select(c => (c, true)));

    public static IEnumerable<JsonObject> Arr(JsonNode? node) =>
        node is JsonArray array ? array.OfType<JsonObject>() : [];

    public static string? Str(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v => v.ToJsonString(),
        _ => null,
    };

    /// <summary>YAML scalars come through as strings: accept both "3" and 3.</summary>
    public static int? Int(JsonNode? node) => Str(node) is { } s && int.TryParse(s.Trim('"'), out var n) ? n : null;

    public static bool True(JsonNode? node) => string.Equals(Str(node)?.Trim('"'), "true", StringComparison.OrdinalIgnoreCase);
}
