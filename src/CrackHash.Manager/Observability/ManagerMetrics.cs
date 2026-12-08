using Prometheus;

namespace CrackHash.Manager.Observability;

public static class ManagerMetrics
{
    public static readonly Counter RequestsCreated = Metrics.CreateCounter(
        "crackhash_manager_requests_created_total", "Client requests accepted (durably stored).");

    public static readonly Counter PartsDispatched = Metrics.CreateCounter(
        "crackhash_manager_parts_dispatched_total", "Parts accepted by the transport.", "transport");

    public static readonly Counter DispatchFailures = Metrics.CreateCounter(
        "crackhash_manager_dispatch_failures_total", "Attempts to hand a part to the transport that failed.", "transport");

    public static readonly Counter Results = Metrics.CreateCounter(
        "crackhash_manager_results_total", "Worker results by outcome (applied, completed, duplicate, ...).", "outcome");

    public static readonly Counter InvalidAnswers = Metrics.CreateCounter(
        "crackhash_manager_invalid_answers_total", "Words reported by workers whose MD5 does not match the request hash.");

    public static readonly Gauge Requests = Metrics.CreateGauge(
        "crackhash_manager_requests", "Requests in storage by status.", "status");

    public static readonly Gauge PendingParts = Metrics.CreateGauge(
        "crackhash_manager_outbox_pending_parts", "Parts waiting in the outbox to be handed to the transport.");

    public static readonly Histogram RequestDuration = Metrics.CreateHistogram(
        "crackhash_manager_request_duration_seconds",
        "Time from request creation to READY.",
        new HistogramConfiguration { Buckets = Histogram.ExponentialBuckets(0.5, 2, 12) });
}
