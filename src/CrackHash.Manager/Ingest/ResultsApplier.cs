using System.Security.Cryptography;
using System.Text;
using CrackHash.Core.Contracts.Generated;
using CrackHash.Manager.Domain;
using CrackHash.Manager.Observability;
using CrackHash.Manager.Storage;

namespace CrackHash.Manager.Ingest;

/// <summary>Stores a worker result. Shared by the HTTP endpoint (Lab 1) and the RabbitMQ consumer (Lab 2/3).</summary>
public sealed class ResultsApplier(IRequestStore store, TimeProvider time, ILogger<ResultsApplier> logger)
{
    public async Task<ApplyOutcome> ApplyAsync(CrackHashWorkerResponse response, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(response.RequestId))
        {
            return Record(ApplyOutcome.UnknownRequest);
        }

        var request = await store.FindAsync(response.RequestId, cancellationToken);
        if (request is null)
        {
            logger.LogWarning("Result for unknown request {RequestId} dropped", response.RequestId);
            return Record(ApplyOutcome.UnknownRequest);
        }

        // Trust, but verify: every answer must be a word of the requested space whose MD5 matches.
        // A worker that reports a wrong word cannot be trusted to have searched its range correctly either,
        // so the whole part is put back into the outbox and computed again instead of being closed.
        var answers = response.Answers.Distinct(StringComparer.Ordinal).ToList();
        if (answers.Any(word => !IsValidAnswer(word, request)))
        {
            ManagerMetrics.InvalidAnswers.Inc();
            logger.LogWarning("Worker result for {RequestId} part {Part} contains a wrong answer: the part will be recomputed",
                response.RequestId, response.PartNumber);
            await store.ResetPartAsync(response.RequestId, response.PartNumber, cancellationToken);
            return Record(ApplyOutcome.Rejected);
        }

        var result = await store.ApplyPartResultAsync(response.RequestId, response.PartNumber, answers, time.GetUtcNow().UtcDateTime, cancellationToken);
        if (result.Outcome == ApplyOutcome.Completed && result.CreatedAt is { } createdAt)
        {
            ManagerMetrics.RequestDuration.Observe((time.GetUtcNow().UtcDateTime - createdAt).TotalSeconds);
        }

        logger.LogInformation("Result for {RequestId} part {Part}: {Outcome}", response.RequestId, response.PartNumber, result.Outcome);
        return Record(result.Outcome);
    }

    private static bool IsValidAnswer(string word, CrackRequest request) =>
        word.Length >= 1
        && word.Length <= request.MaxLength
        && word.All(request.Alphabet.Contains)
        && Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(word))) == request.Hash;

    private static ApplyOutcome Record(ApplyOutcome outcome)
    {
        ManagerMetrics.Results.WithLabels(outcome.ToString().ToLowerInvariant()).Inc();
        return outcome;
    }
}
