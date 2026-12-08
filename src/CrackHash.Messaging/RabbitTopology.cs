using RabbitMQ.Client;

namespace CrackHash.Messaging;

/// <summary>
/// Both the manager and the workers declare the full topology (idempotent), so the order in which
/// services start never leaves a message without a queue to land in.
/// </summary>
public static class RabbitTopology
{
    public static async Task DeclareAsync(IChannel channel, RabbitOptions options, CancellationToken cancellationToken)
    {
        await DeclarePairAsync(channel, options.TasksExchange, options.TasksQueue, options.TasksRoutingKey, cancellationToken);
        await DeclarePairAsync(channel, options.ResultsExchange, options.ResultsQueue, options.ResultsRoutingKey, cancellationToken);
    }

    private static async Task DeclarePairAsync(IChannel channel, string exchange, string queue, string routingKey, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(exchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(queue, exchange, routingKey, cancellationToken: cancellationToken);
    }
}
