using System.Net;
using System.Threading.Channels;
using CrackHash.Core.Contracts;
using CrackHash.Core.Contracts.Generated;

namespace CrackHash.Worker;

/// <summary>Lab 1: tasks accepted by the HTTP endpoint wait here and are processed one by one.</summary>
public sealed class HttpTaskQueue
{
    private readonly Channel<CrackHashManagerRequest> _channel = Channel.CreateUnbounded<CrackHashManagerRequest>();

    public bool TryEnqueue(CrackHashManagerRequest task) => _channel.Writer.TryWrite(task);

    public IAsyncEnumerable<CrackHashManagerRequest> ReadAllAsync(CancellationToken cancellationToken) => _channel.Reader.ReadAllAsync(cancellationToken);
}

public sealed class HttpTaskQueueService(
    HttpTaskQueue queue,
    TaskProcessor processor,
    IHttpClientFactory httpClientFactory,
    WorkerOptions options,
    ILogger<HttpTaskQueueService> logger) : BackgroundService
{
    public const string ClientName = "manager";
    private const int MaxAttempts = 8;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var task in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                var response = await Task.Run(() => processor.Process(task, stoppingToken), stoppingToken);
                await SendResultAsync(response, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                WorkerMetrics.Tasks.WithLabels("rejected").Inc();
                logger.LogError(ex, "Task {RequestId} part {Part} failed", task.RequestId, task.PartNumber);
            }
        }
    }

    private async Task SendResultAsync(CrackHashWorkerResponse response, CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(ClientName);
        var url = $"{options.ManagerUrl.TrimEnd('/')}/internal/api/manager/hash/crack/request";
        var body = XmlContract.Serialize(response);

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                using var content = new ByteArrayContent(body);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(XmlContract.ContentType);
                using var reply = await client.PatchAsync(url, content, cancellationToken);
                if (reply.IsSuccessStatusCode)
                {
                    WorkerMetrics.Tasks.WithLabels("completed").Inc();
                    return;
                }

                if (reply.StatusCode is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError)
                {
                    logger.LogWarning("Manager refused result for {RequestId}: {Status}", response.RequestId, (int)reply.StatusCode);
                    return;
                }

                logger.LogWarning("Manager answered {Status}, retrying", (int)reply.StatusCode);
            }
            catch (HttpRequestException ex)
            {
                logger.LogWarning("Manager unreachable (attempt {Attempt}/{Max}): {Error}", attempt, MaxAttempts, ex.Message);
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 1 << attempt)), cancellationToken);
        }

        logger.LogError("Result for {RequestId} part {Part} could not be delivered and is lost (Lab 1 has no durability)",
            response.RequestId, response.PartNumber);
    }
}
