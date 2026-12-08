using CrackHash.Core.Cracking;

namespace CrackHash.Manager.Options;

public enum StorageKind
{
    /// <summary>Lab 1: thread-safe in-process collections, state is lost on restart.</summary>
    InMemory,

    /// <summary>Lab 2/3: MongoDB replica set, majority writes.</summary>
    Mongo,
}

public enum TransportKind
{
    /// <summary>Lab 1: direct HTTP calls between manager and workers.</summary>
    Http,

    /// <summary>Lab 2/3: RabbitMQ queues with persistent messages and manual acks.</summary>
    Rabbit,
}

public sealed class ManagerOptions
{
    public const string SectionName = "CrackHash";

    public StorageKind Storage { get; set; } = StorageKind.InMemory;

    public TransportKind Transport { get; set; } = TransportKind.Http;

    /// <summary>Number of parts a request is split into; 0 = number of HTTP workers or 4 for RabbitMQ.</summary>
    public int PartCount { get; set; }

    /// <summary>36^7 ≈ 7.8e10 words is already hours of work on a small cluster: longer words are refused outright.</summary>
    public int MaxLengthLimit { get; set; } = 7;

    public string Alphabet { get; set; } = Alphabets.LowercaseAndDigits;

    /// <summary>A request still IN_PROGRESS after this time is moved to ERROR.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromMinutes(15);

    public TimeSpan DispatchPollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long one manager instance owns an undispatched part (several replicas share one outbox).</summary>
    public TimeSpan DispatchLease { get; set; } = TimeSpan.FromSeconds(15);

    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(5);

    public HttpTransportOptions Http { get; set; } = new();

    public ManagerFaults Faults { get; set; } = new();

    public int EffectivePartCount => PartCount > 0
        ? PartCount
        : Transport == TransportKind.Http ? Http.EffectiveWorkerUrls.Count : 4;
}

public sealed class HttpTransportOptions
{
    /// <summary>Base URLs of workers; part N goes to WorkerUrls[N % count].</summary>
    public List<string> WorkerUrls { get; set; } = [];

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public IReadOnlyList<string> EffectiveWorkerUrls => WorkerUrls.Count > 0 ? WorkerUrls : ["http://worker:8080"];
}

/// <summary>
/// Deliberately broken behaviours for teaching: each one makes exactly one fault-tolerance scenario fail.
/// They are off by default and announced loudly in logs and /version.
/// </summary>
public sealed class ManagerFaults
{
    /// <summary>Tasks are published as transient: a RabbitMQ restart loses queued tasks.</summary>
    public bool NonPersistentMessages { get; set; }

    /// <summary>w:1 instead of w:majority: "accepted" requests can be rolled back after primary loss.</summary>
    public bool WriteConcernOne { get; set; }

    /// <summary>Parts are marked dispatched before publishing and publish errors are ignored: tasks vanish while the broker is down.</summary>
    public bool DropTasksWhenBrokerDown { get; set; }

    public IReadOnlyList<string> Enabled()
    {
        var list = new List<string>();
        if (NonPersistentMessages)
        {
            list.Add(nameof(NonPersistentMessages));
        }

        if (WriteConcernOne)
        {
            list.Add(nameof(WriteConcernOne));
        }

        if (DropTasksWhenBrokerDown)
        {
            list.Add(nameof(DropTasksWhenBrokerDown));
        }

        return list;
    }
}
