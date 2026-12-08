using CrackHash.Core.Contracts;
using CrackHash.Core.Contracts.Generated;
using CrackHash.Messaging;

namespace CrackHash.Manager.Ingest;

/// <summary>
/// Lab 2/3: reads worker results from the results queue. A result is acknowledged only after it is stored
/// with majority write concern; if MongoDB is unavailable the message goes back to the queue.
/// While the manager is down, results simply wait in the durable queue.
/// </summary>
public sealed class RabbitResultsConsumerService(
    RabbitOptions rabbit,
    ResultsApplier applier,
    ILogger<RabbitResultsConsumerService> logger) : BackgroundService
{
    private const ushort Prefetch = 32;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var consumer = new ResilientConsumer(rabbit, rabbit.ResultsQueue, Prefetch, autoAck: false, $"crackhash-manager@{Environment.MachineName}", logger);
        return consumer.RunAsync(HandleAsync, stoppingToken);
    }

    private async Task<DeliveryOutcome> HandleAsync(RabbitMQ.Client.Events.BasicDeliverEventArgs delivery, CancellationToken cancellationToken)
    {
        CrackHashWorkerResponse response;
        try
        {
            response = XmlContract.Deserialize<CrackHashWorkerResponse>(delivery.Body.Span);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
        {
            logger.LogError("Malformed result message {MessageId} rejected: {Error}", delivery.BasicProperties.MessageId, ex.Message);
            return DeliveryOutcome.Reject;
        }

        try
        {
            await applier.ApplyAsync(response, cancellationToken);
            return DeliveryOutcome.Ack;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not store result for {RequestId} part {Part}, requeueing: {Error}",
                response.RequestId, response.PartNumber, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken); // avoid a hot requeue loop during failover
            return DeliveryOutcome.Requeue;
        }
    }
}
