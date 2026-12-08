namespace CrackHash.Worker;

public enum WorkerTransport
{
    /// <summary>Lab 1: tasks arrive via HTTP POST, results go back via HTTP PATCH.</summary>
    Http,

    /// <summary>Lab 2/3: tasks and results travel through RabbitMQ.</summary>
    Rabbit,
}

public sealed class WorkerOptions
{
    public const string SectionName = "CrackHash";

    public WorkerTransport Transport { get; set; } = WorkerTransport.Http;

    /// <summary>Threads used for one task; 0 = all available cores (respects container CPU limits).</summary>
    public int Threads { get; set; }

    public int MaxLengthLimit { get; set; } = 10;

    /// <summary>Lab 1: where to PATCH results.</summary>
    public string ManagerUrl { get; set; } = "http://manager:8080";

    public WorkerFaults Faults { get; set; } = new();

    public int EffectiveThreads => Threads > 0 ? Threads : Environment.ProcessorCount;
}

/// <summary>Deliberately broken behaviours for teaching (off by default).</summary>
public sealed class WorkerFaults
{
    /// <summary>Consume with autoAck: a worker killed mid-task loses the task forever.</summary>
    public bool AutoAck { get; set; }

    /// <summary>Results are published as transient: a RabbitMQ restart loses results not yet consumed.</summary>
    public bool NonPersistentMessages { get; set; }

    public IReadOnlyList<string> Enabled()
    {
        var list = new List<string>();
        if (AutoAck)
        {
            list.Add(nameof(AutoAck));
        }

        if (NonPersistentMessages)
        {
            list.Add(nameof(NonPersistentMessages));
        }

        return list;
    }
}
