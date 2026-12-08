using CrackHash.Core.Contracts;
using CrackHash.Core.Contracts.Generated;
using CrackHash.Messaging;
using RabbitMQ.Client.Events;

namespace CrackHash.Worker;

/// <summary>
/// Lab 2/3: takes one task at a time (prefetch 1) with manual acknowledgement.
/// The task is acknowledged only after its result was confirmed by the broker, so a worker that dies
/// at any moment before that leaves the task unacknowledged and RabbitMQ hands it to another worker.
/// </summary>
public sealed class RabbitTaskConsumerService(
    RabbitOptions rabbit,
    WorkerOptions options,
    TaskProcessor processor,
    ConfirmingPublisher publisher,
    ILogger<RabbitTaskConsumerService> logger) : BackgroundService
{
    private const int PublishAttempts = 3;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Faults.AutoAck)
        {
            logger.LogWarning("FAULT AutoAck: tasks are acknowledged on delivery and are lost if this worker dies mid-task");
        }

        var consumer = new ResilientConsumer(rabbit, rabbit.TasksQueue, prefetch: 1, autoAck: options.Faults.AutoAck,
            $"crackhash-worker@{Environment.MachineName}", logger);
        return consumer.RunAsync(HandleAsync, stoppingToken);
    }

    private async Task<DeliveryOutcome> HandleAsync(BasicDeliverEventArgs delivery, CancellationToken cancellationToken)
    {
        CrackHashManagerRequest task;
        CrackHashWorkerResponse response;
        try
        {
            task = XmlContract.Deserialize<CrackHashManagerRequest>(delivery.Body.Span);
            response = await Task.Run(() => processor.Process(task, cancellationToken), cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or InvalidTaskException)
        {
            logger.LogError("Task {MessageId} rejected as invalid: {Error}", delivery.BasicProperties.MessageId, ex.Message);
            WorkerMetrics.Tasks.WithLabels("rejected").Inc();
            return DeliveryOutcome.Reject;
        }
        catch (OperationCanceledException)
        {
            WorkerMetrics.Tasks.WithLabels("cancelled").Inc();
            throw; // shutting down: leave unacknowledged, the broker redelivers to another worker
        }

        var body = XmlContract.Serialize(response);
        for (var attempt = 1; attempt <= PublishAttempts; attempt++)
        {
            try
            {
                await publisher.PublishAsync(
                    rabbit.ResultsExchange,
                    rabbit.ResultsRoutingKey,
                    body,
                    messageId: $"{response.RequestId}:{response.PartNumber}",
                    persistent: !options.Faults.NonPersistentMessages,
                    cancellationToken);
                WorkerMetrics.Tasks.WithLabels("completed").Inc();
                return DeliveryOutcome.Ack;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Result publish attempt {Attempt}/{Max} for {RequestId} part {Part} failed: {Error}",
                    attempt, PublishAttempts, response.RequestId, response.PartNumber, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken);
            }
        }

        // The result could not be handed over: give the task back so that it is recomputed later.
        WorkerMetrics.Tasks.WithLabels("requeued").Inc();
        return DeliveryOutcome.Requeue;
    }
}
