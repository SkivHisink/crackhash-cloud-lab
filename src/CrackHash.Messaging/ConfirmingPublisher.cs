using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace CrackHash.Messaging;

/// <summary>
/// Publishes with publisher confirms and the mandatory flag: <see cref="PublishAsync"/> completes only after
/// the broker has taken responsibility for the message (persisted it for durable queues), and throws otherwise.
/// Callers treat an exception as "not sent" and retry later — the message must stay in their own storage until then.
/// </summary>
public sealed class ConfirmingPublisher : IAsyncDisposable
{
    private readonly RabbitOptions _options;
    private readonly string _clientName;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;
    private IChannel? _channel;

    public ConfirmingPublisher(RabbitOptions options, string clientName, ILogger logger)
    {
        _options = options;
        _clientName = clientName;
        _logger = logger;
    }

    public async Task PublishAsync(
        string exchange,
        string routingKey,
        ReadOnlyMemory<byte> body,
        string messageId,
        bool persistent,
        CancellationToken cancellationToken,
        TimeSpan? timeToLive = null)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var channel = await EnsureChannelAsync(cancellationToken);
            var properties = new BasicProperties
            {
                ContentType = "application/xml",
                MessageId = messageId,
                DeliveryMode = persistent ? DeliveryModes.Persistent : DeliveryModes.Transient,
            };
            if (timeToLive is { } ttl)
            {
                // A task nobody took before its request's deadline is discarded by the broker instead of occupying workers.
                properties.Expiration = ((long)Math.Max(1000, ttl.TotalMilliseconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            await channel.BasicPublishAsync(exchange, routingKey, mandatory: true, properties, body, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Publish to {Exchange}/{RoutingKey} failed, connection will be recreated", exchange, routingKey);
            await ResetAsync();
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ResetAsync();
        _gate.Dispose();
    }

    private async Task<IChannel> EnsureChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true } && _connection is { IsOpen: true })
        {
            return _channel;
        }

        await ResetAsync();
        _connection = await RabbitConnectionFactory.ConnectAsync(_options, _clientName, cancellationToken);
        var channelOptions = new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);
        _channel = await _connection.CreateChannelAsync(channelOptions, cancellationToken);
        await RabbitTopology.DeclareAsync(_channel, _options, cancellationToken);
        _logger.LogInformation("Publisher connected to RabbitMQ {Host}:{Port}", _options.Host, _options.Port);
        return _channel;
    }

    private async Task ResetAsync()
    {
        var channel = _channel;
        var connection = _connection;
        _channel = null;
        _connection = null;

        try
        {
            if (channel is not null)
            {
                await channel.DisposeAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignoring error while disposing publisher channel");
        }

        try
        {
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignoring error while disposing publisher connection");
        }
    }
}
