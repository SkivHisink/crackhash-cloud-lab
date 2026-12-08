using CrackHash.Core;
using CrackHash.Core.Contracts;
using CrackHash.Core.Contracts.Generated;
using CrackHash.Messaging;
using CrackHash.Worker;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Prometheus;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o =>
{
    o.UseUtcTimestamp = true;
    o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
});

var options = builder.Configuration.GetSection(WorkerOptions.SectionName).Get<WorkerOptions>() ?? new WorkerOptions();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<TaskProcessor>();
builder.Services.AddHealthChecks();

if (options.Transport == WorkerTransport.Rabbit)
{
    var rabbit = builder.Configuration.GetSection(RabbitOptions.SectionName).Get<RabbitOptions>() ?? new RabbitOptions();
    builder.Services.AddSingleton(rabbit);
    builder.Services.AddSingleton(sp => new ConfirmingPublisher(
        rabbit, $"crackhash-worker-publisher@{Environment.MachineName}", sp.GetRequiredService<ILogger<ConfirmingPublisher>>()));
    builder.Services.AddHostedService<RabbitTaskConsumerService>();
}
else
{
    builder.Services.AddSingleton<HttpTaskQueue>();
    builder.Services.AddHttpClient(HttpTaskQueueService.ClientName, c => c.Timeout = TimeSpan.FromSeconds(10));
    builder.Services.AddHostedService<HttpTaskQueueService>();
}

var app = builder.Build();
var log = app.Services.GetRequiredService<ILogger<Program>>();
log.LogInformation("CrackHash worker: transport {Transport}, {Threads} thread(s) per task", options.Transport, options.EffectiveThreads);
foreach (var fault in options.Faults.Enabled())
{
    log.LogWarning("FAULT INJECTION ENABLED: {Fault} — this instance is intentionally NOT fault tolerant", fault);
}

if (options.Transport == WorkerTransport.Http)
{
    app.MapPost("/internal/api/worker/hash/crack/task", async (HttpRequest http, HttpTaskQueue queue, TaskProcessor processor, CancellationToken ct) =>
    {
        try
        {
            var task = await XmlContract.DeserializeAsync<CrackHashManagerRequest>(http.Body, ct);
            processor.Validate(task);
            return queue.TryEnqueue(task) ? Results.Accepted() : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or InvalidTaskException)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    });
}

app.MapGet("/version", () => Results.Ok(new
{
    service = "crackhash-worker",
    version = BuildInfo.Version,
    commit = BuildInfo.Commit,
    transport = options.Transport.ToString(),
    threads = options.EffectiveThreads,
    faults = options.Faults.Enabled(),
}));
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready");
app.MapMetrics();

app.Run();
