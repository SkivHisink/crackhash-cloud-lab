using CrackHash.Manager.Api;
using CrackHash.Manager.Dispatch;
using CrackHash.Manager.Maintenance;
using CrackHash.Manager.Options;
using CrackHash.Manager.Ingest;
using CrackHash.Manager.Storage;
using CrackHash.Messaging;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using MongoDB.Driver;
using Prometheus;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o =>
{
    o.UseUtcTimestamp = true;
    o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
});

var options = builder.Configuration.GetSection(ManagerOptions.SectionName).Get<ManagerOptions>() ?? new ManagerOptions();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(options.Faults);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<DispatchSignal>();
builder.Services.AddSingleton<RequestService>();
builder.Services.AddSingleton<ResultsApplier>();
builder.Services.AddHostedService<OutboxDispatcherService>();
builder.Services.AddHostedService<RequestSweeperService>();
var health = builder.Services.AddHealthChecks();

switch (options.Storage)
{
    case StorageKind.Mongo:
        var mongo = builder.Configuration.GetSection(MongoOptions.SectionName).Get<MongoOptions>() ?? new MongoOptions();
        builder.Services.AddSingleton(mongo);
        builder.Services.AddSingleton<IMongoClient>(_ => MongoRequestStore.CreateClient(mongo));
        builder.Services.AddSingleton<MongoRequestStore>();
        builder.Services.AddSingleton<IRequestStore>(sp => sp.GetRequiredService<MongoRequestStore>());
        builder.Services.AddHostedService<MongoIndexInitializer>();
        health.AddCheck<MongoHealthCheck>("mongodb", tags: ["ready"]);
        break;
    default:
        builder.Services.AddSingleton<IRequestStore, InMemoryRequestStore>();
        break;
}

switch (options.Transport)
{
    case TransportKind.Rabbit:
        var rabbit = builder.Configuration.GetSection(RabbitOptions.SectionName).Get<RabbitOptions>() ?? new RabbitOptions();
        builder.Services.AddSingleton(rabbit);
        builder.Services.AddSingleton(sp => new ConfirmingPublisher(
            rabbit, $"crackhash-manager-publisher@{Environment.MachineName}", sp.GetRequiredService<ILogger<ConfirmingPublisher>>()));
        builder.Services.AddSingleton<IPartDispatcher, RabbitPartDispatcher>();
        builder.Services.AddHostedService<RabbitResultsConsumerService>();
        break;
    default:
        builder.Services.AddHttpClient(HttpPartDispatcher.ClientName, c => c.Timeout = options.Http.RequestTimeout);
        builder.Services.AddSingleton<IPartDispatcher, HttpPartDispatcher>();
        break;
}

var app = builder.Build();
var log = app.Services.GetRequiredService<ILogger<Program>>();
log.LogInformation("CrackHash manager: storage {Storage}, transport {Transport}, {PartCount} parts per request",
    options.Storage, options.Transport, options.EffectivePartCount);
if (options.Storage == StorageKind.InMemory && options.Transport == TransportKind.Rabbit)
{
    log.LogWarning("In-memory storage with RabbitMQ transport: requests are lost on manager restart");
}

foreach (var fault in options.Faults.Enabled())
{
    log.LogWarning("FAULT INJECTION ENABLED: {Fault} — this instance is intentionally NOT fault tolerant", fault);
}

app.UseHttpMetrics();
app.MapPublicApi();
if (options.Transport == TransportKind.Http)
{
    app.MapInternalApi();
}

app.MapServiceInfo(options);
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });
app.MapMetrics();

app.Run();

public partial class Program;
