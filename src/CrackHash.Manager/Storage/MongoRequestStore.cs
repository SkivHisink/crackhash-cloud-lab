using CrackHash.Manager.Domain;
using CrackHash.Manager.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Driver;

namespace CrackHash.Manager.Storage;

public sealed class MongoOptions
{
    public const string SectionName = "Mongo";

    /// <summary>Replica set URI, e.g. mongodb://mongo1,mongo2,mongo3/?replicaSet=rs0</summary>
    public string ConnectionString { get; set; } = "mongodb://mongo1:27017,mongo2:27017,mongo3:27017/?replicaSet=rs0";

    public string Database { get; set; } = "crackhash";

    /// <summary>How long a majority write may wait for replication before the API answers 503.</summary>
    public TimeSpan WriteTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public TimeSpan ServerSelectionTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Upper bound for waiting on one server response. Must exceed <see cref="WriteTimeout"/>.
    /// Without it an operation sent to a primary that vanished without closing its connections
    /// (pod force-deleted, node lost) waits forever and silently stalls the background service that issued it.
    /// </summary>
    public TimeSpan SocketTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>READY/ERROR requests are deleted by a TTL index after this time.</summary>
    public TimeSpan FinishedRequestRetention { get; set; } = TimeSpan.FromDays(7);
}

/// <summary>
/// Lab 2/3 storage. Every write uses w:majority + journal, every read uses readConcern majority:
/// the API never reports state that could be rolled back after a primary failover.
/// </summary>
public sealed class MongoRequestStore : IRequestStore
{
    private const string CollectionName = "requests";
    private readonly IMongoCollection<CrackRequest> _collection;
    private readonly TimeSpan _retention;

    static MongoRequestStore()
    {
        ConventionRegistry.Register(
            "crackhash",
            new ConventionPack { new CamelCaseElementNameConvention(), new IgnoreExtraElementsConvention(true) },
            type => type.Namespace?.StartsWith("CrackHash", StringComparison.Ordinal) == true);

        BsonClassMap.TryRegisterClassMap<CrackRequest>(map =>
        {
            map.AutoMap();
            map.MapIdMember(r => r.Id);
        });
    }

    public MongoRequestStore(IMongoClient client, MongoOptions options, ManagerFaults faults)
    {
        _retention = options.FinishedRequestRetention;
        var writeConcern = faults.WriteConcernOne
            ? WriteConcern.W1
            : WriteConcern.WMajority.With(wTimeout: options.WriteTimeout, journal: true);

        _collection = client.GetDatabase(options.Database)
            .GetCollection<CrackRequest>(CollectionName)
            .WithWriteConcern(writeConcern)
            .WithReadConcern(faults.WriteConcernOne ? ReadConcern.Local : ReadConcern.Majority);
    }

    public static MongoClient CreateClient(MongoOptions options)
    {
        var settings = MongoClientSettings.FromConnectionString(options.ConnectionString);
        settings.ServerSelectionTimeout = options.ServerSelectionTimeout;
        settings.ConnectTimeout = TimeSpan.FromSeconds(5);
        settings.SocketTimeout = options.SocketTimeout;
        settings.RetryWrites = true;
        settings.RetryReads = true;
        settings.ApplicationName = "crackhash-manager";
        return new MongoClient(settings);
    }

    public async Task EnsureIndexesAsync(CancellationToken cancellationToken)
    {
        var keys = Builders<CrackRequest>.IndexKeys;
        await _collection.Indexes.CreateManyAsync(
            [
                new CreateIndexModel<CrackRequest>(keys.Ascending(r => r.Status).Ascending(r => r.DeadlineAt)),
                new CreateIndexModel<CrackRequest>(keys.Ascending(r => r.Status).Ascending("parts.dispatched")),

                // Finished requests are kept for a while and then removed by MongoDB itself: the volume never fills up.
                new CreateIndexModel<CrackRequest>(keys.Ascending(r => r.CompletedAt), new CreateIndexOptions { ExpireAfter = _retention }),
            ],
            cancellationToken);
    }

    public Task CreateAsync(CrackRequest request, CancellationToken cancellationToken) =>
        _collection.InsertOneAsync(request, cancellationToken: cancellationToken);

    public async Task<CrackRequest?> FindAsync(string id, CancellationToken cancellationToken) =>
        await _collection.Find(r => r.Id == id).FirstOrDefaultAsync(cancellationToken);

    public async Task<ApplyResult> ApplyPartResultAsync(string id, int partNumber, IReadOnlyCollection<string> words, DateTime now, CancellationToken cancellationToken)
    {
        var wordsArray = new BsonArray(words);
        FilterDefinition<CrackRequest> filter = new BsonDocument
        {
            { "_id", id },
            { "status", RequestStatus.InProgress },
            { "parts", new BsonDocument("$elemMatch", new BsonDocument { { "number", partNumber }, { "done", false } }) },
        };
        UpdateDefinition<CrackRequest> update = new BsonDocument
        {
            { "$set", new BsonDocument { { "parts.$.done", true }, { "parts.$.completedAt", now }, { "parts.$.words", wordsArray } } },
            { "$inc", new BsonDocument("doneCount", 1) },
            { "$addToSet", new BsonDocument("words", new BsonDocument("$each", wordsArray)) },
        };

        var updated = await _collection.FindOneAndUpdateAsync(
            filter,
            update,
            new FindOneAndUpdateOptions<CrackRequest> { ReturnDocument = ReturnDocument.After },
            cancellationToken);

        if (updated is null)
        {
            var existing = await FindAsync(id, cancellationToken);
            return existing switch
            {
                null => new ApplyResult(ApplyOutcome.UnknownRequest),
                _ when partNumber < 0 || partNumber >= existing.PartCount => new ApplyResult(ApplyOutcome.InvalidPart),
                _ when existing.Status != RequestStatus.InProgress => new ApplyResult(ApplyOutcome.NotInProgress),
                _ => new ApplyResult(ApplyOutcome.Duplicate),
            };
        }

        if (updated.DoneCount < updated.PartCount)
        {
            return new ApplyResult(ApplyOutcome.Applied, updated.CreatedAt);
        }

        // Last part: switch to READY. If we crash right here, FinalizeCompletedAsync repairs it.
        await _collection.UpdateOneAsync(
            r => r.Id == id && r.Status == RequestStatus.InProgress,
            Builders<CrackRequest>.Update.Set(r => r.Status, RequestStatus.Ready).Set(r => r.CompletedAt, now),
            cancellationToken: cancellationToken);
        return new ApplyResult(ApplyOutcome.Completed, updated.CreatedAt);
    }

    public async Task<IReadOnlyList<PendingPart>> FindUndispatchedAsync(DateTime now, int limit, CancellationToken cancellationToken)
    {
        FilterDefinition<CrackRequest> filter = new BsonDocument
        {
            { "status", RequestStatus.InProgress },
            { "parts", new BsonDocument("$elemMatch", DispatchableCondition(now)) },
        };

        var requests = await _collection.Find(filter).Limit(limit).ToListAsync(cancellationToken);
        return requests
            .SelectMany(r => r.Parts
                .Where(p => !p.Dispatched && !p.Done && (p.LeaseUntil is null || p.LeaseUntil < now))
                .Select(p => new PendingPart(r.Id, p.Number, r.PartCount, r.Hash, r.MaxLength, r.Alphabet, r.DeadlineAt)))
            .Take(limit)
            .ToList();
    }

    public async Task<bool> TryLeaseAsync(string id, int partNumber, DateTime now, DateTime leaseUntil, string owner, CancellationToken cancellationToken)
    {
        var condition = DispatchableCondition(now);
        condition.Add("number", partNumber);
        FilterDefinition<CrackRequest> filter = new BsonDocument
        {
            { "_id", id },
            { "status", RequestStatus.InProgress },
            { "parts", new BsonDocument("$elemMatch", condition) },
        };
        UpdateDefinition<CrackRequest> update = new BsonDocument("$set", new BsonDocument { { "parts.$.leaseUntil", leaseUntil }, { "parts.$.leaseOwner", owner } });
        var result = await _collection.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount == 1;
    }

    public async Task ReleaseLeaseAsync(string id, int partNumber, string owner, CancellationToken cancellationToken)
    {
        FilterDefinition<CrackRequest> filter = new BsonDocument
        {
            { "_id", id },
            { "parts", new BsonDocument("$elemMatch", new BsonDocument { { "number", partNumber }, { "leaseOwner", owner } }) },
        };
        UpdateDefinition<CrackRequest> update = new BsonDocument("$set", new BsonDocument { { "parts.$.leaseUntil", BsonNull.Value }, { "parts.$.leaseOwner", BsonNull.Value } });
        await _collection.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
    }

    public async Task ResetPartAsync(string id, int partNumber, CancellationToken cancellationToken)
    {
        FilterDefinition<CrackRequest> filter = new BsonDocument
        {
            { "_id", id },
            { "status", RequestStatus.InProgress },
            { "parts", new BsonDocument("$elemMatch", new BsonDocument { { "number", partNumber }, { "done", false } }) },
        };
        UpdateDefinition<CrackRequest> update = new BsonDocument("$set", new BsonDocument
        {
            { "parts.$.dispatched", false },
            { "parts.$.leaseUntil", BsonNull.Value },
            { "parts.$.leaseOwner", BsonNull.Value },
        });
        await _collection.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
    }

    public Task MarkDispatchedAsync(string id, int partNumber, DateTime now, CancellationToken cancellationToken) =>
        UpdatePartAsync(id, partNumber, new BsonDocument { { "parts.$.dispatched", true }, { "parts.$.dispatchedAt", now } }, cancellationToken);

    public async Task<long> ExpireAsync(DateTime now, CancellationToken cancellationToken)
    {
        // A request whose last part is stored but whose READY switch was interrupted is complete, not late.
        FilterDefinition<CrackRequest> filter = new BsonDocument
        {
            { "status", RequestStatus.InProgress },
            { "deadlineAt", new BsonDocument("$lt", now) },
            { "$expr", new BsonDocument("$lt", new BsonArray { "$doneCount", "$partCount" }) },
        };
        var result = await _collection.UpdateManyAsync(
            filter,
            Builders<CrackRequest>.Update.Set(r => r.Status, RequestStatus.Error).Set(r => r.CompletedAt, now),
            cancellationToken: cancellationToken);
        return result.ModifiedCount;
    }

    public async Task<long> FinalizeCompletedAsync(DateTime now, CancellationToken cancellationToken)
    {
        FilterDefinition<CrackRequest> filter = new BsonDocument
        {
            { "status", RequestStatus.InProgress },
            { "$expr", new BsonDocument("$gte", new BsonArray { "$doneCount", "$partCount" }) },
        };
        var result = await _collection.UpdateManyAsync(
            filter,
            Builders<CrackRequest>.Update.Set(r => r.Status, RequestStatus.Ready).Set(r => r.CompletedAt, now),
            cancellationToken: cancellationToken);
        return result.ModifiedCount;
    }

    public async Task<StoreStats> GetStatsAsync(CancellationToken cancellationToken)
    {
        var byStatus = await _collection.Aggregate()
            .Group(new BsonDocument { { "_id", "$status" }, { "n", new BsonDocument("$sum", 1) } })
            .ToListAsync(cancellationToken);
        long Count(string status) => byStatus.FirstOrDefault(d => d["_id"] == status)?["n"].ToInt64() ?? 0;

        var pending = await _collection.Aggregate()
            .Match(r => r.Status == RequestStatus.InProgress)
            .Unwind<CrackRequest, BsonDocument>(r => r.Parts)
            .Match(new BsonDocument { { "parts.dispatched", false }, { "parts.done", false } })
            .Count()
            .FirstOrDefaultAsync(cancellationToken);

        return new StoreStats(Count(RequestStatus.InProgress), Count(RequestStatus.Ready), Count(RequestStatus.Error), pending?.Count ?? 0);
    }

    private static BsonDocument DispatchableCondition(DateTime now) => new()
    {
        { "dispatched", false },
        { "done", false },
        {
            "$or", new BsonArray
            {
                new BsonDocument("leaseUntil", BsonNull.Value),
                new BsonDocument("leaseUntil", new BsonDocument("$lt", now)),
            }
        },
    };

    private async Task UpdatePartAsync(string id, int partNumber, BsonDocument set, CancellationToken cancellationToken)
    {
        FilterDefinition<CrackRequest> filter = new BsonDocument
        {
            { "_id", id },
            { "parts", new BsonDocument("$elemMatch", new BsonDocument("number", partNumber)) },
        };
        UpdateDefinition<CrackRequest> update = new BsonDocument("$set", set);
        await _collection.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
    }
}
