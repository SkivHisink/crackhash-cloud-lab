using CrackHash.Manager.Observability;
using CrackHash.Manager.Options;
using CrackHash.Manager.Storage;

namespace CrackHash.Manager.Dispatch;

/// <summary>Wakes the dispatcher immediately after a new request is stored instead of waiting for the next poll.</summary>
public sealed class DispatchSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Notify()
    {
        try
        {
            if (_signal.CurrentCount == 0)
            {
                _signal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Already signalled.
        }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _signal.WaitAsync(timeout, cancellationToken);
}

/// <summary>
/// Transactional outbox: parts are stored together with the request and sent from here.
/// If the transport is down, parts simply stay undispatched in the database and are retried —
/// the client already got its requestId, nothing is lost. A part is marked dispatched only after
/// the transport confirmed it, so a crash in between leads to a duplicate send (handled idempotently), never to a loss.
/// </summary>
public sealed class OutboxDispatcherService(
    IRequestStore store,
    IPartDispatcher dispatcher,
    DispatchSignal signal,
    ManagerOptions options,
    TimeProvider time,
    ILogger<OutboxDispatcherService> logger) : BackgroundService
{
    private const int BatchSize = 100;

    /// <summary>Identifies this replica as the owner of the leases it takes.</summary>
    private readonly string _instanceId = $"{System.Environment.MachineName}-{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var faults = options.Faults;
        logger.LogInformation("Outbox dispatcher started (transport {Transport})", dispatcher.Transport);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await signal.WaitAsync(options.DispatchPollInterval, stoppingToken);
                await DispatchPendingAsync(faults.DropTasksWhenBrokerDown, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Outbox pass failed, will retry: {Error}", ex.Message);
            }
        }
    }

    private async Task DispatchPendingAsync(bool dropWhenTransportDown, CancellationToken cancellationToken)
    {
        var pending = await store.FindUndispatchedAsync(time.GetUtcNow().UtcDateTime, BatchSize, cancellationToken);
        foreach (var part in pending)
        {
            var now = time.GetUtcNow().UtcDateTime; // fresh per part: a slow pass must not take already-expired leases
            if (!await store.TryLeaseAsync(part.RequestId, part.PartNumber, now, now + options.DispatchLease, _instanceId, cancellationToken))
            {
                continue; // another manager replica owns it or it is already sent
            }

            if (dropWhenTransportDown)
            {
                // FAULT (teaching): optimistic "fire and forget" — the part counts as sent even if the broker is down.
                await store.MarkDispatchedAsync(part.RequestId, part.PartNumber, now, cancellationToken);
                try
                {
                    await dispatcher.DispatchAsync(part, cancellationToken);
                    ManagerMetrics.PartsDispatched.WithLabels(dispatcher.Transport).Inc();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError("FAULT DropTasksWhenBrokerDown: part {Part} of {RequestId} is lost: {Error}", part.PartNumber, part.RequestId, ex.Message);
                }

                continue;
            }

            try
            {
                await dispatcher.DispatchAsync(part, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ManagerMetrics.DispatchFailures.WithLabels(dispatcher.Transport).Inc();
                logger.LogWarning("Transport {Transport} did not accept part {Part} of {RequestId}, kept in outbox: {Error}",
                    dispatcher.Transport, part.PartNumber, part.RequestId, ex.Message);
                await store.ReleaseLeaseAsync(part.RequestId, part.PartNumber, _instanceId, cancellationToken);
                return; // transport is likely down: stop this pass, retry after the poll interval
            }

            await store.MarkDispatchedAsync(part.RequestId, part.PartNumber, time.GetUtcNow().UtcDateTime, cancellationToken);
            ManagerMetrics.PartsDispatched.WithLabels(dispatcher.Transport).Inc();
            logger.LogInformation("Dispatched part {Part}/{PartCount} of {RequestId} via {Transport}",
                part.PartNumber, part.PartCount, part.RequestId, dispatcher.Transport);
        }
    }
}
