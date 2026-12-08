namespace CrackHash.Messaging;

public sealed class RabbitOptions
{
    public const string SectionName = "Rabbit";

    public string Host { get; set; } = "rabbitmq";

    public int Port { get; set; } = 5672;

    public string VirtualHost { get; set; } = "/";

    public string User { get; set; } = "guest";

    public string Password { get; set; } = "guest";

    /// <summary>Manager → workers. Direct exchange, durable queue.</summary>
    public string TasksExchange { get; set; } = "crackhash.tasks";

    public string TasksQueue { get; set; } = "crackhash.tasks";

    public string TasksRoutingKey { get; set; } = "task";

    /// <summary>Workers → manager. Direct exchange, durable queue.</summary>
    public string ResultsExchange { get; set; } = "crackhash.results";

    public string ResultsQueue { get; set; } = "crackhash.results";

    public string ResultsRoutingKey { get; set; } = "result";

    /// <summary>Delay between reconnection attempts when the broker is unavailable.</summary>
    public TimeSpan ReconnectDelay { get; set; } = TimeSpan.FromSeconds(3);
}
