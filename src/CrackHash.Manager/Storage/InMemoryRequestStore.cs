using System.Collections.Concurrent;
using CrackHash.Manager.Domain;

namespace CrackHash.Manager.Storage;

/// <summary>
/// Lab 1 storage: a concurrent dictionary of requests; each request is mutated under its own lock
/// and readers always get a snapshot copy.
/// </summary>
public sealed class InMemoryRequestStore : IRequestStore
{
    private readonly ConcurrentDictionary<string, CrackRequest> _requests = new(StringComparer.Ordinal);

    public Task CreateAsync(CrackRequest request, CancellationToken cancellationToken)
    {
        if (!_requests.TryAdd(request.Id, request.Clone()))
        {
            throw new InvalidOperationException($"Request {request.Id} already exists");
        }

        return Task.CompletedTask;
    }

    public Task<CrackRequest?> FindAsync(string id, CancellationToken cancellationToken)
    {
        if (!_requests.TryGetValue(id, out var request))
        {
            return Task.FromResult<CrackRequest?>(null);
        }

        lock (request)
        {
            return Task.FromResult<CrackRequest?>(request.Clone());
        }
    }

    public Task<ApplyResult> ApplyPartResultAsync(string id, int partNumber, IReadOnlyCollection<string> words, DateTime now, CancellationToken cancellationToken)
    {
        if (!_requests.TryGetValue(id, out var request))
        {
            return Task.FromResult(new ApplyResult(ApplyOutcome.UnknownRequest));
        }

        lock (request)
        {
            if (partNumber < 0 || partNumber >= request.PartCount)
            {
                return Task.FromResult(new ApplyResult(ApplyOutcome.InvalidPart));
            }

            if (request.Status != RequestStatus.InProgress)
            {
                return Task.FromResult(new ApplyResult(ApplyOutcome.NotInProgress));
            }

            var part = request.Parts[partNumber];
            if (part.Done)
            {
                return Task.FromResult(new ApplyResult(ApplyOutcome.Duplicate));
            }

            part.Done = true;
            part.CompletedAt = now;
            part.Words = [.. words];
            request.DoneCount++;
            foreach (var word in words.Where(w => !request.Words.Contains(w)))
            {
                request.Words.Add(word);
            }

            if (request.DoneCount < request.PartCount)
            {
                return Task.FromResult(new ApplyResult(ApplyOutcome.Applied, request.CreatedAt));
            }

            request.Status = RequestStatus.Ready;
            request.CompletedAt = now;
            return Task.FromResult(new ApplyResult(ApplyOutcome.Completed, request.CreatedAt));
        }
    }

    public Task<IReadOnlyList<PendingPart>> FindUndispatchedAsync(DateTime now, int limit, CancellationToken cancellationToken)
    {
        var result = new List<PendingPart>();
        foreach (var request in _requests.Values)
        {
            lock (request)
            {
                if (request.Status != RequestStatus.InProgress)
                {
                    continue;
                }

                result.AddRange(request.Parts
                    .Where(p => IsDispatchable(p, now))
                    .Select(p => new PendingPart(request.Id, p.Number, request.PartCount, request.Hash, request.MaxLength, request.Alphabet, request.DeadlineAt)));
            }

            if (result.Count >= limit)
            {
                break;
            }
        }

        return Task.FromResult<IReadOnlyList<PendingPart>>(result.Take(limit).ToList());
    }

    public Task<bool> TryLeaseAsync(string id, int partNumber, DateTime now, DateTime leaseUntil, string owner, CancellationToken cancellationToken)
    {
        return Task.FromResult(Mutate(id, partNumber, (request, part) =>
        {
            if (request.Status != RequestStatus.InProgress || !IsDispatchable(part, now))
            {
                return false;
            }

            part.LeaseUntil = leaseUntil;
            part.LeaseOwner = owner;
            return true;
        }));
    }

    public Task ReleaseLeaseAsync(string id, int partNumber, string owner, CancellationToken cancellationToken)
    {
        Mutate(id, partNumber, (_, part) =>
        {
            if (part.LeaseOwner != owner)
            {
                return false;
            }

            part.LeaseUntil = null;
            part.LeaseOwner = null;
            return true;
        });
        return Task.CompletedTask;
    }

    public Task ResetPartAsync(string id, int partNumber, CancellationToken cancellationToken)
    {
        Mutate(id, partNumber, (request, part) =>
        {
            if (request.Status != RequestStatus.InProgress || part.Done)
            {
                return false;
            }

            part.Dispatched = false;
            part.LeaseUntil = null;
            part.LeaseOwner = null;
            return true;
        });
        return Task.CompletedTask;
    }

    public Task MarkDispatchedAsync(string id, int partNumber, DateTime now, CancellationToken cancellationToken)
    {
        Mutate(id, partNumber, (_, part) =>
        {
            part.Dispatched = true;
            part.DispatchedAt = now;
            return true;
        });
        return Task.CompletedTask;
    }

    public Task<long> ExpireAsync(DateTime now, CancellationToken cancellationToken)
    {
        long count = 0;
        foreach (var request in _requests.Values)
        {
            lock (request)
            {
                if (request.Status == RequestStatus.InProgress && request.DeadlineAt < now && request.DoneCount < request.PartCount)
                {
                    request.Status = RequestStatus.Error;
                    request.CompletedAt = now;
                    count++;
                }
            }
        }

        return Task.FromResult(count);
    }

    public Task<long> FinalizeCompletedAsync(DateTime now, CancellationToken cancellationToken) => Task.FromResult(0L);

    public Task<StoreStats> GetStatsAsync(CancellationToken cancellationToken)
    {
        long inProgress = 0, ready = 0, error = 0, pending = 0;
        foreach (var request in _requests.Values)
        {
            lock (request)
            {
                switch (request.Status)
                {
                    case RequestStatus.InProgress:
                        inProgress++;
                        pending += request.Parts.Count(p => !p.Dispatched && !p.Done);
                        break;
                    case RequestStatus.Ready:
                        ready++;
                        break;
                    default:
                        error++;
                        break;
                }
            }
        }

        return Task.FromResult(new StoreStats(inProgress, ready, error, pending));
    }

    private static bool IsDispatchable(RequestPart part, DateTime now) =>
        !part.Dispatched && !part.Done && (part.LeaseUntil is null || part.LeaseUntil < now);

    private bool Mutate(string id, int partNumber, Func<CrackRequest, RequestPart, bool> action)
    {
        if (!_requests.TryGetValue(id, out var request))
        {
            return false;
        }

        lock (request)
        {
            return partNumber >= 0 && partNumber < request.Parts.Count && action(request, request.Parts[partNumber]);
        }
    }
}
