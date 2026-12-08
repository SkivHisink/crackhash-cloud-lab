using RabbitMQ.Client;

namespace CrackHash.Messaging;

public static class RabbitConnectionFactory
{
    /// <summary>
    /// Automatic recovery is deliberately disabled: every component owns an explicit reconnect loop,
    /// which keeps the failure behaviour easy to reason about (and to demonstrate) during the lab.
    /// </summary>
    public static Task<IConnection> ConnectAsync(RabbitOptions options, string clientName, CancellationToken cancellationToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = options.Host,
            Port = options.Port,
            VirtualHost = options.VirtualHost,
            UserName = options.User,
            Password = options.Password,
            ClientProvidedName = clientName,
            AutomaticRecoveryEnabled = false,
            TopologyRecoveryEnabled = false,
            RequestedHeartbeat = TimeSpan.FromSeconds(15),
        };

        return factory.CreateConnectionAsync(cancellationToken);
    }
}
