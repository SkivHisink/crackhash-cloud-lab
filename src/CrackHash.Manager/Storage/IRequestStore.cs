using CrackHash.Manager.Domain;

namespace CrackHash.Manager.Storage;

public interface IRequestStore
{
    /// <summary>Durably stores a new request (for MongoDB: acknowledged by the replica set majority).</summary>
    Task CreateAsync(CrackRequest request, CancellationToken cancellationToken);

    Task<CrackRequest?> FindAsync(string id, CancellationToken cancellationToken);

    /// <summary>Idempotent: a repeated result for the same part changes nothing and reports <see cref="ApplyOutcome.Duplicate"/>.</summary>
    Task<ApplyResult> ApplyPartResultAsync(string id, int partNumber, IReadOnlyCollection<string> words, DateTime now, CancellationToken cancellationToken);

    Task<IReadOnlyList<PendingPart>> FindUndispatchedAsync(DateTime now, int limit, CancellationToken cancellationToken);

    /// <summary>Claims the right to dispatch a part until <paramref name="leaseUntil"/>; false if someone else holds it or it is already sent.</summary>
    Task<bool> TryLeaseAsync(string id, int partNumber, DateTime now, DateTime leaseUntil, string owner, CancellationToken cancellationToken);

    /// <summary>Releases the lease only if <paramref name="owner"/> still holds it (it may have expired and been taken over).</summary>
    Task ReleaseLeaseAsync(string id, int partNumber, string owner, CancellationToken cancellationToken);

    /// <summary>Puts an unfinished part back into the outbox (e.g. its result was rejected), so it is computed again.</summary>
    Task ResetPartAsync(string id, int partNumber, CancellationToken cancellationToken);

    Task MarkDispatchedAsync(string id, int partNumber, DateTime now, CancellationToken cancellationToken);

    /// <summary>IN_PROGRESS requests past their deadline → ERROR (never a request whose parts are all done).</summary>
    Task<long> ExpireAsync(DateTime now, CancellationToken cancellationToken);

    /// <summary>Repairs requests whose last part was stored but the READY switch was interrupted.</summary>
    Task<long> FinalizeCompletedAsync(DateTime now, CancellationToken cancellationToken);

    Task<StoreStats> GetStatsAsync(CancellationToken cancellationToken);
}
