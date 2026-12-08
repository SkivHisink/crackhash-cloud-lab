using CrackHash.Core.Contracts;
using CrackHash.Core.Contracts.Generated;
using CrackHash.Manager.Domain;
using CrackHash.Manager.Options;
using CrackHash.Messaging;

namespace CrackHash.Manager.Dispatch;

/// <summary>Hands one part to the transport. Must throw unless the transport has taken responsibility for the task.</summary>
public interface IPartDispatcher
{
    string Transport { get; }

    Task DispatchAsync(PendingPart part, CancellationToken cancellationToken);
}

public static class TaskMessages
{
    public static CrackHashManagerRequest ToMessage(PendingPart part)
    {
        var message = new CrackHashManagerRequest
        {
            RequestId = part.RequestId,
            PartNumber = part.PartNumber,
            PartCount = part.PartCount,
            Hash = part.Hash,
            MaxLength = part.MaxLength,
        };
        foreach (var symbol in part.Alphabet)
        {
            message.Alphabet.Add(symbol.ToString());
        }

        return message;
    }
}

/// <summary>Lab 1: POST the task to a worker; part N goes to worker N % count.</summary>
public sealed class HttpPartDispatcher(IHttpClientFactory httpClientFactory, ManagerOptions options) : IPartDispatcher
{
    public const string ClientName = "workers";

    public string Transport => "http";

    public async Task DispatchAsync(PendingPart part, CancellationToken cancellationToken)
    {
        var workers = options.Http.EffectiveWorkerUrls;
        var baseUrl = workers[part.PartNumber % workers.Count].TrimEnd('/');
        using var content = new ByteArrayContent(XmlContract.Serialize(TaskMessages.ToMessage(part)));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(XmlContract.ContentType);

        var client = httpClientFactory.CreateClient(ClientName);
        using var response = await client.PostAsync($"{baseUrl}/internal/api/worker/hash/crack/task", content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

/// <summary>Lab 2/3: publish the task to the tasks exchange and wait for the broker confirm.</summary>
public sealed class RabbitPartDispatcher(ConfirmingPublisher publisher, RabbitOptions rabbit, ManagerOptions options, TimeProvider time) : IPartDispatcher
{
    public string Transport => "rabbitmq";

    public Task DispatchAsync(PendingPart part, CancellationToken cancellationToken) =>
        publisher.PublishAsync(
            rabbit.TasksExchange,
            rabbit.TasksRoutingKey,
            XmlContract.Serialize(TaskMessages.ToMessage(part)),
            messageId: $"{part.RequestId}:{part.PartNumber}",
            persistent: !options.Faults.NonPersistentMessages,
            cancellationToken,
            timeToLive: part.DeadlineAt - time.GetUtcNow().UtcDateTime);
}
