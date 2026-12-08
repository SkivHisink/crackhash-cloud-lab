using CrackHash.Core;
using CrackHash.Core.Contracts;
using CrackHash.Core.Contracts.Generated;
using CrackHash.Manager.Domain;
using CrackHash.Manager.Options;
using CrackHash.Manager.Ingest;
using MongoDB.Driver;

namespace CrackHash.Manager.Api;

public static class Endpoints
{
    public static void MapPublicApi(this WebApplication app)
    {
        app.MapPost("/api/hash/crack", async (CrackHashRequestDto dto, RequestService service, ILogger<RequestService> logger, CancellationToken ct) =>
        {
            try
            {
                var requestId = await service.CreateAsync(dto, ct);
                logger.LogInformation("Accepted request {RequestId} (maxLength {MaxLength})", requestId, dto.MaxLength);
                return Results.Ok(new CrackHashResponseDto(requestId));
            }
            catch (ValidationFailedException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (Exception ex) when (IsStorageUnavailable(ex))
            {
                // Not stored with the required durability → the request is NOT accepted, the client may retry.
                logger.LogWarning("Request rejected, storage unavailable: {Error}", ex.Message);
                return Results.Problem("Storage is temporarily unavailable, request was not accepted", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapGet("/api/hash/status", async (string? requestId, RequestService service, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(requestId))
            {
                return Results.Problem("requestId query parameter is required", statusCode: StatusCodes.Status400BadRequest);
            }

            try
            {
                var status = await service.GetStatusAsync(requestId, ct);
                return status is null ? Results.NotFound() : Results.Ok(status);
            }
            catch (Exception ex) when (IsStorageUnavailable(ex))
            {
                return Results.Problem("Storage is temporarily unavailable", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });
    }

    /// <summary>Lab 1 only: workers report results over HTTP.</summary>
    public static void MapInternalApi(this WebApplication app)
    {
        app.MapPatch("/internal/api/manager/hash/crack/request", async (HttpRequest http, ResultsApplier applier, CancellationToken ct) =>
        {
            CrackHashWorkerResponse response;
            try
            {
                response = await XmlContract.DeserializeAsync<CrackHashWorkerResponse>(http.Body, ct);
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
            }

            return await applier.ApplyAsync(response, ct) switch
            {
                ApplyOutcome.UnknownRequest => Results.NotFound(),
                ApplyOutcome.InvalidPart => Results.Problem("Invalid part number", statusCode: StatusCodes.Status400BadRequest),
                _ => Results.Ok(),
            };
        });
    }

    public static void MapServiceInfo(this WebApplication app, ManagerOptions options)
    {
        app.MapGet("/version", () => Results.Ok(new
        {
            service = "crackhash-manager",
            version = BuildInfo.Version,
            commit = BuildInfo.Commit,
            storage = options.Storage.ToString(),
            transport = options.Transport.ToString(),
            partCount = options.EffectivePartCount,
            faults = options.Faults.Enabled(),
        }));
    }

    private static bool IsStorageUnavailable(Exception ex) =>
        ex is MongoException or TimeoutException;
}
