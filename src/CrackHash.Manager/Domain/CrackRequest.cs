namespace CrackHash.Manager.Domain;

public static class RequestStatus
{
    public const string InProgress = "IN_PROGRESS";
    public const string Ready = "READY";
    public const string Error = "ERROR";
}

/// <summary>One client request and the state of each of its parts (the parts list doubles as the outbox).</summary>
public sealed class CrackRequest
{
    public required string Id { get; set; }

    public required string Hash { get; set; }

    public int MaxLength { get; set; }

    public required string Alphabet { get; set; }

    public int PartCount { get; set; }

    public string Status { get; set; } = RequestStatus.InProgress;

    public DateTime CreatedAt { get; set; }

    public DateTime DeadlineAt { get; set; }

    public DateTime? CompletedAt { get; set; }

    public int DoneCount { get; set; }

    public List<string> Words { get; set; } = [];

    public List<RequestPart> Parts { get; set; } = [];

    public CrackRequest Clone() => new()
    {
        Id = Id,
        Hash = Hash,
        MaxLength = MaxLength,
        Alphabet = Alphabet,
        PartCount = PartCount,
        Status = Status,
        CreatedAt = CreatedAt,
        DeadlineAt = DeadlineAt,
        CompletedAt = CompletedAt,
        DoneCount = DoneCount,
        Words = [.. Words],
        Parts = Parts.Select(p => p.Clone()).ToList(),
    };
}

public sealed class RequestPart
{
    public int Number { get; set; }

    /// <summary>The transport (HTTP worker or broker) confirmed it took the task.</summary>
    public bool Dispatched { get; set; }

    public DateTime? DispatchedAt { get; set; }

    /// <summary>Until this moment one manager instance owns the right to dispatch the part.</summary>
    public DateTime? LeaseUntil { get; set; }

    /// <summary>Manager instance holding the lease: only the owner may release it.</summary>
    public string? LeaseOwner { get; set; }

    public bool Done { get; set; }

    public DateTime? CompletedAt { get; set; }

    public List<string> Words { get; set; } = [];

    public RequestPart Clone() => new()
    {
        Number = Number,
        Dispatched = Dispatched,
        DispatchedAt = DispatchedAt,
        LeaseUntil = LeaseUntil,
        LeaseOwner = LeaseOwner,
        Done = Done,
        CompletedAt = CompletedAt,
        Words = [.. Words],
    };
}

/// <summary>A part that still has to be handed to a worker.</summary>
public sealed record PendingPart(string RequestId, int PartNumber, int PartCount, string Hash, int MaxLength, string Alphabet, DateTime DeadlineAt);

public enum ApplyOutcome
{
    /// <summary>Part result stored, request still has unfinished parts.</summary>
    Applied,

    /// <summary>Part result stored and it was the last one: request is READY.</summary>
    Completed,

    /// <summary>The same part was already stored (redelivery / duplicate processing) — ignored.</summary>
    Duplicate,

    UnknownRequest,

    /// <summary>Request is already READY or ERROR.</summary>
    NotInProgress,

    InvalidPart,

    /// <summary>The worker's answer was wrong (hash mismatch or impossible word): the part is computed again.</summary>
    Rejected,
}

public sealed record ApplyResult(ApplyOutcome Outcome, DateTime? CreatedAt = null);

public sealed record StoreStats(long InProgress, long Ready, long Error, long PendingParts);
