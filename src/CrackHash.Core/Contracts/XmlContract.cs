using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Xml;
using System.Xml.Schema;
using System.Xml.Serialization;
using CrackHash.Core.Contracts.Generated;

namespace CrackHash.Core.Contracts;

/// <summary>
/// XML (de)serialization of manager/worker messages. Incoming payloads are validated against
/// the same XSD the classes were generated from, so malformed messages are rejected early.
/// </summary>
public static class XmlContract
{
    public const string ContentType = "application/xml";

    private static readonly ConcurrentDictionary<Type, XmlSerializer> Serializers = new();
    private static readonly Lazy<XmlSchemaSet> Schemas = new(LoadSchemas);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static byte[] Serialize<T>(T message)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(message);
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = Utf8NoBom, Indent = false }))
        {
            GetSerializer(typeof(T)).Serialize(writer, message);
        }

        return stream.ToArray();
    }

    public static T Deserialize<T>(ReadOnlySpan<byte> payload)
        where T : class
    {
        var settings = new XmlReaderSettings
        {
            ValidationType = ValidationType.Schema,
            Schemas = Schemas.Value,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        settings.ValidationFlags |= XmlSchemaValidationFlags.ReportValidationWarnings;
        settings.ValidationEventHandler += static (_, e) =>
            throw new InvalidDataException($"XML message does not match schema: {e.Message}", e.Exception);

        try
        {
            using var stream = new MemoryStream(payload.ToArray(), writable: false);
            using var reader = XmlReader.Create(stream, settings);
            var result = GetSerializer(typeof(T)).Deserialize(reader) as T;
            return result ?? throw new InvalidDataException($"Payload is not a {typeof(T).Name}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or XmlException)
        {
            // XmlSerializer wraps reader/validation errors; expose a single exception type to callers.
            var root = ex.InnerException as InvalidDataException;
            throw root ?? new InvalidDataException($"Payload is not a valid {typeof(T).Name}: {ex.GetBaseException().Message}", ex);
        }
    }

    public static async Task<T> DeserializeAsync<T>(Stream body, CancellationToken cancellationToken)
        where T : class
    {
        using var buffer = new MemoryStream();
        await body.CopyToAsync(buffer, cancellationToken);
        return Deserialize<T>(buffer.ToArray());
    }

    private static XmlSerializer GetSerializer(Type type) => Serializers.GetOrAdd(type, static t => new XmlSerializer(t));

    private static XmlSchemaSet LoadSchemas()
    {
        var set = new XmlSchemaSet { XmlResolver = null };
        var assembly = typeof(CrackHashManagerRequest).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".xsd", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"Missing embedded schema {name}");
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            set.Add(null, reader);
        }

        set.Compile();
        return set;
    }
}
