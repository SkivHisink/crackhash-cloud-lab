using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CrackHash.Core.Contracts;
using CrackHash.Core.Contracts.Generated;
using CrackHash.Core.Cracking;
using CrackHash.Manager.Api;
using CrackHash.Manager.Dispatch;
using CrackHash.Manager.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CrackHash.Manager.Tests;

/// <summary>Lab 1 configuration (in-memory + HTTP) end to end, with the worker side simulated in-process.</summary>
public class ManagerApiTests : IClassFixture<ManagerApiTests.Factory>
{
    private const string AbcdHash = "e2fc714c4727ee9395f324cd2e7f331f";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Factory _factory;

    public ManagerApiTests(Factory factory) => _factory = factory;

    [Theory]
    [InlineData("""{"hash":"xyz","maxLength":4}""")]
    [InlineData("""{"hash":"e2fc714c4727ee9395f324cd2e7f331f","maxLength":0}""")]
    [InlineData("""{"hash":"e2fc714c4727ee9395f324cd2e7f331f","maxLength":99}""")]
    [InlineData("""{"hash":"e2fc714c4727ee9395f324cd2e7f331f"}""")]
    public async Task Crack_RejectsInvalidInput(string body)
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync("/api/hash/crack", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Status_UnknownRequest_Returns404()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync($"/api/hash/status?requestId={Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task FullFlow_InProgressThenReady_DuplicatesAndFakeAnswersIgnored()
    {
        using var client = _factory.CreateClient();

        var created = await client.PostAsJsonAsync("/api/hash/crack", new { hash = AbcdHash.ToUpperInvariant(), maxLength = 4 });
        created.EnsureSuccessStatusCode();
        var requestId = (await created.Content.ReadFromJsonAsync<CrackHashResponseDto>(Json))!.RequestId;

        var status = await GetStatusAsync(client, requestId);
        Assert.Equal(RequestStatus.InProgress, status.Status);
        Assert.Null(status.Data);

        var parts = await _factory.Dispatcher.WaitForPartsAsync(requestId, TimeSpan.FromSeconds(10));
        Assert.Equal(3, parts.Count);
        var space = new WordSpace(Alphabets.LowercaseAndDigits, 4);

        foreach (var part in parts)
        {
            var (start, end) = space.GetPartRange(part.PartNumber, part.PartCount);
            var words = BruteForcer.Crack(part.Hash, space, start, end, 2, CancellationToken.None).ToList();

            // A lying worker adds "zzzz" — the manager verifies MD5 and must drop it.
            await PatchAsync(client, requestId, part.PartNumber, [.. words, "zzzz"]);
            if (part.PartNumber < parts.Count - 1)
            {
                Assert.Equal(RequestStatus.InProgress, (await GetStatusAsync(client, requestId)).Status);
            }

            await PatchAsync(client, requestId, part.PartNumber, words); // duplicate delivery
        }

        status = await GetStatusAsync(client, requestId);
        Assert.Equal(RequestStatus.Ready, status.Status);
        Assert.Equal(["abcd"], status.Data);
    }

    [Fact]
    public async Task Version_ReportsModeAndNoFaults()
    {
        using var client = _factory.CreateClient();

        var info = await client.GetFromJsonAsync<JsonElement>("/version");

        Assert.Equal("InMemory", info.GetProperty("storage").GetString());
        Assert.Equal("Http", info.GetProperty("transport").GetString());
        Assert.Equal(0, info.GetProperty("faults").GetArrayLength());
    }

    private static async Task<RequestStatusDto> GetStatusAsync(HttpClient client, string requestId) =>
        (await client.GetFromJsonAsync<RequestStatusDto>($"/api/hash/status?requestId={requestId}", Json))!;

    private static async Task PatchAsync(HttpClient client, string requestId, int partNumber, IEnumerable<string> words)
    {
        var response = new CrackHashWorkerResponse { RequestId = requestId, PartNumber = partNumber };
        foreach (var word in words)
        {
            response.Answers.Add(word);
        }

        using var content = new ByteArrayContent(XmlContract.Serialize(response));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(XmlContract.ContentType);
        using var reply = await client.PatchAsync("/internal/api/manager/hash/crack/request", content);
        reply.EnsureSuccessStatusCode();
    }

    public sealed class Factory : WebApplicationFactory<Program>
    {
        public RecordingDispatcher Dispatcher { get; } = new();

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            builder.UseSetting("CrackHash:PartCount", "3");
            builder.UseSetting("CrackHash:DispatchPollInterval", "00:00:00.200");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPartDispatcher>();
                services.AddSingleton<IPartDispatcher>(Dispatcher);
            });
        }
    }

    public sealed class RecordingDispatcher : IPartDispatcher
    {
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, PendingPart>> _parts = new();

        public string Transport => "test";

        public Task DispatchAsync(PendingPart part, CancellationToken cancellationToken)
        {
            _parts.GetOrAdd(part.RequestId, _ => new()).TryAdd(part.PartNumber, part);
            return Task.CompletedTask;
        }

        public async Task<IReadOnlyList<PendingPart>> WaitForPartsAsync(string requestId, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (_parts.TryGetValue(requestId, out var parts) && parts.Count > 0 && parts.Count == parts.First().Value.PartCount)
                {
                    return parts.Values.OrderBy(p => p.PartNumber).ToList();
                }

                await Task.Delay(50);
            }

            throw new TimeoutException($"Parts of {requestId} were not dispatched in time");
        }
    }
}
