using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace CrackHash.Messaging;

/// <summary>What the handler decided to do with a delivery.</summary>
public enum DeliveryOutcome
{
    /// <summary>Processed: acknowledge, the broker forgets the message.</summary>
    Ack,

    /// <summary>Temporary failure: return the message to the queue for another attempt.</summary>
    Requeue,

    /// <summary>Poison message (cannot ever be processed): drop it.</summary>
    Reject,
}

/// <summary>
/// Consumes one queue with manual acknowledgements and reconnects forever when the broker goes away.
/// Unacknowledged deliveries of a dead connection are redelivered by the broker to another consumer.
/// </summary>
public sealed class ResilientConsumer
{
    private readonly RabbitOptions _options;
    private readonly string _queue;
    private readonly ushort _prefetch;
    private readonly bool _autoAck;
    private readonly string _clientName;
    private readonly ILogger _logger;

    public ResilientConsumer(RabbitOptions options, string queue, ushort prefetch, bool autoAck, string clientName, ILogger logger)
    {
        _options = options;
        _queue = queue;
        _prefetch = prefetch;
        _autoAck = autoAck;
        _clientName = clientName;
        _logger = logger;
    }

    public bool IsConnected { get; private set; }

    public async Task RunAsync(Func<BasicDeliverEventArgs, CancellationToken, Task<DeliveryOutcome>> handler, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeUntilDisconnectedAsync(handler, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Consumer of {Queue} lost broker connection: {Error}. Reconnecting in {Delay}",
                    _queue, ex.Message, _options.ReconnectDelay);
            }
            finally
            {
                IsConnected = false;
            }

            try
            {
                await Task.Delay(_options.ReconnectDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ConsumeUntilDisconnectedAsync(
        Func<BasicDeliverEventArgs, CancellationToken, Task<DeliveryOutcome>> handler,
        CancellationToken stoppingToken)
    {
        await using var connection = await RabbitConnectionFactory.ConnectAsync(_options, _clientName, stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await RabbitTopology.DeclareAsync(channel, _options, stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: _prefetch, global: false, stoppingToken);

        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.ConnectionShutdownAsync += (_, args) =>
        {
            disconnected.TrySetException(new IOException($"Connection closed: {args.ReplyText}"));
            return Task.CompletedTask;
        };
        channel.ChannelShutdownAsync += (_, args) =>
        {
            disconnected.TrySetException(new IOException($"Channel closed: {args.ReplyText}"));
            return Task.CompletedTask;
        };

        var consumer = new AsyncEventingBasicConsumer(channel);

        // The broker may cancel a consumer while the channel stays open (queue deleted, node failover):
        // treat it like a disconnect and subscribe again.
        consumer.UnregisteredAsync += (_, _) =>
        {
            disconnected.TrySetException(new IOException($"Consumer of {_queue} was cancelled"));
            return Task.CompletedTask;
        };

        consumer.ReceivedAsync += async (_, delivery) =>
        {
            DeliveryOutcome outcome;
            try
            {
                outcome = await handler(delivery, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Shutting down mid-processing: leave the delivery unacknowledged, the broker redelivers it.
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Handler for {Queue} failed, message will be requeued", _queue);
                outcome = DeliveryOutcome.Requeue;
            }

            if (_autoAck)
            {
                return;
            }

            try
            {
                switch (outcome)
                {
                    case DeliveryOutcome.Ack:
                        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, CancellationToken.None);
                        break;
                    case DeliveryOutcome.Requeue:
                        await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, CancellationToken.None);
                        break;
                    case DeliveryOutcome.Reject:
                        await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, CancellationToken.None);
                        break;
                }
            }
            catch (Exception ex)
            {
                // The channel died while we were processing: the broker will redeliver, nothing else to do.
                _logger.LogWarning("Could not settle delivery {Tag} on {Queue}: {Error}", delivery.DeliveryTag, _queue, ex.Message);
            }
        };

        await channel.BasicConsumeAsync(_queue, autoAck: _autoAck, consumer, stoppingToken);
        IsConnected = true;
        _logger.LogInformation("Consuming {Queue} (prefetch {Prefetch}, autoAck {AutoAck})", _queue, _prefetch, _autoAck);

        await using (stoppingToken.Register(() => disconnected.TrySetCanceled(stoppingToken)))
        {
            await disconnected.Task;
        }
    }
}
