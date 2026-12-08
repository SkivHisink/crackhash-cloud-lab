using CrackHash.Manager.Domain;
using CrackHash.Manager.Storage;

namespace CrackHash.Manager.Tests;

public class InMemoryRequestStoreTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private static CrackRequest NewRequest(int parts = 3, string id = "r1") => new()
    {
        Id = id,
        Hash = "e2fc714c4727ee9395f324cd2e7f331f",
        MaxLength = 4,
        Alphabet = "abcd",
        PartCount = parts,
        CreatedAt = Now,
        DeadlineAt = Now.AddMinutes(10),
        Parts = Enumerable.Range(0, parts).Select(n => new RequestPart { Number = n }).ToList(),
    };

    [Fact]
    public async Task LastPart_CompletesRequest_AndDuplicatesAreIgnored()
    {
        var store = new InMemoryRequestStore();
        await store.CreateAsync(NewRequest(), CancellationToken.None);

        Assert.Equal(ApplyOutcome.Applied, (await store.ApplyPartResultAsync("r1", 0, [], Now, CancellationToken.None)).Outcome);
        Assert.Equal(ApplyOutcome.Duplicate, (await store.ApplyPartResultAsync("r1", 0, ["x"], Now, CancellationToken.None)).Outcome);
        Assert.Equal(ApplyOutcome.Applied, (await store.ApplyPartResultAsync("r1", 2, ["abcd"], Now, CancellationToken.None)).Outcome);
        Assert.Equal(ApplyOutcome.Completed, (await store.ApplyPartResultAsync("r1", 1, [], Now, CancellationToken.None)).Outcome);
        Assert.Equal(ApplyOutcome.NotInProgress, (await store.ApplyPartResultAsync("r1", 1, [], Now, CancellationToken.None)).Outcome);

        var request = await store.FindAsync("r1", CancellationToken.None);
        Assert.NotNull(request);
        Assert.Equal(RequestStatus.Ready, request.Status);
        Assert.Equal(3, request.DoneCount);
        Assert.Equal(["abcd"], request.Words);
    }

    [Fact]
    public async Task Apply_RejectsUnknownRequestAndInvalidPart()
    {
        var store = new InMemoryRequestStore();
        await store.CreateAsync(NewRequest(), CancellationToken.None);

        Assert.Equal(ApplyOutcome.UnknownRequest, (await store.ApplyPartResultAsync("nope", 0, [], Now, CancellationToken.None)).Outcome);
        Assert.Equal(ApplyOutcome.InvalidPart, (await store.ApplyPartResultAsync("r1", 3, [], Now, CancellationToken.None)).Outcome);
        Assert.Equal(ApplyOutcome.InvalidPart, (await store.ApplyPartResultAsync("r1", -1, [], Now, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task Lease_IsExclusiveUntilReleasedOrExpired()
    {
        var store = new InMemoryRequestStore();
        await store.CreateAsync(NewRequest(), CancellationToken.None);

        Assert.True(await store.TryLeaseAsync("r1", 0, Now, Now.AddSeconds(15), "A", CancellationToken.None));
        Assert.False(await store.TryLeaseAsync("r1", 0, Now, Now.AddSeconds(15), "B", CancellationToken.None));
        Assert.True(await store.TryLeaseAsync("r1", 0, Now.AddSeconds(16), Now.AddSeconds(30), "B", CancellationToken.None));

        // A's lease expired and B took over: A must not be able to release B's lease.
        await store.ReleaseLeaseAsync("r1", 0, "A", CancellationToken.None);
        Assert.False(await store.TryLeaseAsync("r1", 0, Now.AddSeconds(17), Now.AddSeconds(40), "C", CancellationToken.None));

        await store.ReleaseLeaseAsync("r1", 0, "B", CancellationToken.None);
        Assert.True(await store.TryLeaseAsync("r1", 0, Now.AddSeconds(17), Now.AddSeconds(40), "C", CancellationToken.None));
    }

    [Fact]
    public async Task Expire_NeverTurnsACompleteRequestIntoError()
    {
        var store = new InMemoryRequestStore();
        var request = NewRequest(parts: 2);
        request.Parts.ForEach(p => p.Done = true);
        request.DoneCount = 2; // all parts stored, READY switch interrupted by a crash
        await store.CreateAsync(request, CancellationToken.None);

        Assert.Equal(0, await store.ExpireAsync(Now.AddHours(1), CancellationToken.None));
        Assert.Equal(RequestStatus.InProgress, (await store.FindAsync("r1", CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task ResetPart_PutsUnfinishedPartBackIntoOutbox()
    {
        var store = new InMemoryRequestStore();
        await store.CreateAsync(NewRequest(parts: 2), CancellationToken.None);
        await store.MarkDispatchedAsync("r1", 0, Now, CancellationToken.None);
        await store.MarkDispatchedAsync("r1", 1, Now, CancellationToken.None);
        await store.ApplyPartResultAsync("r1", 1, [], Now, CancellationToken.None);

        await store.ResetPartAsync("r1", 0, CancellationToken.None);
        await store.ResetPartAsync("r1", 1, CancellationToken.None); // done parts stay done

        var pending = await store.FindUndispatchedAsync(Now, 10, CancellationToken.None);
        Assert.Equal([0], pending.Select(p => p.PartNumber));
    }

    [Fact]
    public async Task Undispatched_ExcludesDispatchedLeasedAndDoneParts()
    {
        var store = new InMemoryRequestStore();
        await store.CreateAsync(NewRequest(parts: 4), CancellationToken.None);

        await store.MarkDispatchedAsync("r1", 0, Now, CancellationToken.None);
        await store.TryLeaseAsync("r1", 1, Now, Now.AddSeconds(15), "A", CancellationToken.None);
        await store.ApplyPartResultAsync("r1", 2, [], Now, CancellationToken.None);

        var pending = await store.FindUndispatchedAsync(Now, 100, CancellationToken.None);

        Assert.Equal([3], pending.Select(p => p.PartNumber));
        Assert.Equal(1, (await store.GetStatsAsync(CancellationToken.None)).PendingParts - 1); // part 1 is leased but not sent
    }

    [Fact]
    public async Task Expire_MovesOverdueRequestsToError()
    {
        var store = new InMemoryRequestStore();
        await store.CreateAsync(NewRequest(), CancellationToken.None);

        Assert.Equal(0, await store.ExpireAsync(Now.AddMinutes(5), CancellationToken.None));
        Assert.Equal(1, await store.ExpireAsync(Now.AddMinutes(11), CancellationToken.None));

        var request = await store.FindAsync("r1", CancellationToken.None);
        Assert.Equal(RequestStatus.Error, request!.Status);
        Assert.Empty(await store.FindUndispatchedAsync(Now.AddMinutes(11), 100, CancellationToken.None));
    }

    [Fact]
    public async Task Find_ReturnsSnapshot_NotLiveObject()
    {
        var store = new InMemoryRequestStore();
        await store.CreateAsync(NewRequest(), CancellationToken.None);

        var snapshot = await store.FindAsync("r1", CancellationToken.None);
        snapshot!.Status = RequestStatus.Error;

        Assert.Equal(RequestStatus.InProgress, (await store.FindAsync("r1", CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task ConcurrentResults_AreCountedOnce()
    {
        var store = new InMemoryRequestStore();
        await store.CreateAsync(NewRequest(parts: 8), CancellationToken.None);

        // Every part delivered 5 times concurrently (redeliveries / duplicate processing).
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 40).Select(i =>
            Task.Run(() => store.ApplyPartResultAsync("r1", i % 8, [], Now, CancellationToken.None))));

        Assert.Equal(1, outcomes.Count(o => o.Outcome == ApplyOutcome.Completed));
        Assert.Equal(7, outcomes.Count(o => o.Outcome == ApplyOutcome.Applied));
        Assert.Equal(8, (await store.FindAsync("r1", CancellationToken.None))!.DoneCount);
    }
}
