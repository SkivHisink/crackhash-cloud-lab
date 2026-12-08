using CrackHash.Core.Cracking;
using CrackHash.Manager.Dispatch;
using CrackHash.Manager.Domain;
using CrackHash.Manager.Observability;
using CrackHash.Manager.Options;
using CrackHash.Manager.Storage;

namespace CrackHash.Manager.Api;

public sealed record CrackHashRequestDto(string? Hash, int? MaxLength);

public sealed record CrackHashResponseDto(string RequestId);

public sealed record RequestStatusDto(string Status, IReadOnlyList<string>? Data);

public sealed class ValidationFailedException(string message) : Exception(message);

public sealed class RequestService(IRequestStore store, DispatchSignal signal, ManagerOptions options, TimeProvider time)
{
    public async Task<string> CreateAsync(CrackHashRequestDto dto, CancellationToken cancellationToken)
    {
        if (!HashFormat.TryNormalize(dto.Hash, out var hash))
        {
            throw new ValidationFailedException("hash must be an MD5 digest: 32 hexadecimal characters");
        }

        var limit = Math.Min(options.MaxLengthLimit, WordSpace.MaxSupportedLength);
        if (dto.MaxLength is not { } maxLength || maxLength < 1 || maxLength > limit)
        {
            throw new ValidationFailedException($"maxLength must be an integer in [1, {limit}]");
        }

        var now = time.GetUtcNow().UtcDateTime;
        var partCount = options.EffectivePartCount;
        var request = new CrackRequest
        {
            Id = Guid.NewGuid().ToString(),
            Hash = hash,
            MaxLength = maxLength,
            Alphabet = options.Alphabet,
            PartCount = partCount,
            CreatedAt = now,
            DeadlineAt = now + options.RequestTimeout,
            Parts = Enumerable.Range(0, partCount).Select(n => new RequestPart { Number = n }).ToList(),
        };

        // For MongoDB this returns only after the replica set majority acknowledged the write.
        await store.CreateAsync(request, cancellationToken);
        ManagerMetrics.RequestsCreated.Inc();
        signal.Notify();
        return request.Id;
    }

    public async Task<RequestStatusDto?> GetStatusAsync(string requestId, CancellationToken cancellationToken)
    {
        var request = await store.FindAsync(requestId, cancellationToken);
        return request switch
        {
            null => null,
            { Status: RequestStatus.InProgress } => new RequestStatusDto(RequestStatus.InProgress, null),
            _ => new RequestStatusDto(request.Status, request.Words.Order(StringComparer.Ordinal).ToList()),
        };
    }
}
