using CrackHash.Manager.Domain;
using CrackHash.Manager.Observability;
using CrackHash.Manager.Options;
using CrackHash.Manager.Storage;

namespace CrackHash.Manager.Maintenance;

/// <summary>Moves timed-out requests to ERROR, repairs half-finished READY switches and refreshes gauges.</summary>
public sealed class RequestSweeperService(
    IRequestStore store,
    ManagerOptions options,
    TimeProvider time,
    ILogger<RequestSweeperService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.SweepInterval, time);
        do
        {
            try
            {
                var now = time.GetUtcNow().UtcDateTime;

                // Repair first: a request whose parts are all stored is complete, even if its deadline has passed.
                var repaired = await store.FinalizeCompletedAsync(now, stoppingToken);
                if (repaired > 0)
                {
                    logger.LogInformation("{Count} fully answered request(s) switched to READY by the sweeper", repaired);
                }

                var expired = await store.ExpireAsync(now, stoppingToken);
                if (expired > 0)
                {
                    logger.LogWarning("{Count} request(s) exceeded {Timeout} and moved to ERROR", expired, options.RequestTimeout);
                }

                var stats = await store.GetStatsAsync(stoppingToken);
                ManagerMetrics.Requests.WithLabels(RequestStatus.InProgress).Set(stats.InProgress);
                ManagerMetrics.Requests.WithLabels(RequestStatus.Ready).Set(stats.Ready);
                ManagerMetrics.Requests.WithLabels(RequestStatus.Error).Set(stats.Error);
                ManagerMetrics.PendingParts.Set(stats.PendingParts);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Sweeper pass failed: {Error}", ex.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
