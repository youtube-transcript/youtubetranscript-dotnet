using System.Text.Json;
using Xunit;

namespace YouTubeTranscriptNet.Tests;

public class BatchesAndAccountTests
{
    private const string BatchJson = """{"id":"b1","status":"processing","name":"n","sourceType":"items","lang":"auto","totalCredits":2,"counts":{"total":2,"pending":1,"success":1,"failed":0}}""";

    private static string Page(string status) =>
        $$$"""{"batch":{"id":"b1","status":"{{{status}}}","counts":{"total":2,"pending":0,"success":2,"failed":0}},"items":[{"id":"i1","status":"success","externalId":"jNQXAC9IVRw","words":40}]}""";

    private static WaitOptions Fast(TimeSpan? timeout = null) => new()
    {
        PollInterval = TimeSpan.FromMilliseconds(5),
        Timeout = timeout ?? TimeSpan.FromSeconds(5),
    };

    [Fact]
    public async Task UsageParsesCreditsAndLimits()
    {
        var handler = new FakeHandler().Json(200, """
            {"credits":{"balance":10,"freeToday":{"limit":3,"used":1,"remaining":2,"resetsAt":"2026-12-03T00:00:00.000Z"},"available":12,"hasPurchased":true},
             "batch":{"itemsPerJob":100},"limits":{"taskConcurrency":4,"activeTasks":1}}
            """);
        using var client = TestClient.Create(handler);

        var usage = await client.Account.UsageAsync();

        Assert.Equal(12, usage.Credits.Available);
        Assert.Equal(10, usage.Credits.Balance);
        Assert.Equal(2, usage.Credits.FreeToday.Remaining);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero), usage.Credits.FreeToday.ResetsAt);
        Assert.True(usage.Credits.HasPurchased);
        Assert.Equal(100, usage.Batch.ItemsPerJob);
        Assert.Equal(4, usage.Limits.TaskConcurrency);
        Assert.Equal(JsonValueKind.Number, usage.Raw.GetProperty("credits").GetProperty("available").ValueKind);
    }

    [Fact]
    public async Task CreateFromItemsWrapsLinksAsUrlObjects()
    {
        var handler = new FakeHandler().Json(202, $$"""{"batch":{{BatchJson}}}""");
        using var client = TestClient.Create(handler);

        var batch = await client.Batches.CreateAsync(new CreateBatchOptions
        {
            Items = new[] { "https://youtu.be/jNQXAC9IVRw", "https://youtu.be/9bZkp7q19f0" },
            Language = "en",
            Name = "n",
        });

        var request = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.test/v1/batch", request.Uri.ToString());
        using var body = JsonDocument.Parse(request.Body!);
        var items = body.RootElement.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal("https://youtu.be/9bZkp7q19f0", items[1].GetProperty("url").GetString());
        Assert.Equal("en", body.RootElement.GetProperty("language").GetString());
        Assert.False(body.RootElement.TryGetProperty("playlist", out _));
        Assert.Equal("b1", batch.Id);
        Assert.Equal("processing", batch.Status);
        Assert.Equal(2, batch.TotalCredits);
        Assert.Equal(1, batch.Counts.Success);
        Assert.Equal("b1", batch.Raw.GetProperty("id").GetString());
    }

    [Fact]
    public async Task CreateFromPlaylistAndChannelSendTheirFields()
    {
        var handler = new FakeHandler().Json(202, $$"""{"batch":{{BatchJson}}}""").Json(202, $$"""{"batch":{{BatchJson}}}""");
        using var client = TestClient.Create(handler);

        await client.Batches.CreateAsync(new CreateBatchOptions { Playlist = "PL123", Limit = 10 });
        await client.Batches.CreateAsync(new CreateBatchOptions { Channel = "@jawed" });

        using var first = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.Equal("PL123", first.RootElement.GetProperty("playlist").GetString());
        Assert.Equal(10, first.RootElement.GetProperty("limit").GetInt32());
        using var second = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.Equal("@jawed", second.RootElement.GetProperty("channel").GetString());
    }

    [Fact]
    public async Task CreateRejectsNoSourceOrSeveralSourcesLocally()
    {
        var handler = new FakeHandler();
        using var client = TestClient.Create(handler);

        var none = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Batches.CreateAsync(new CreateBatchOptions()));
        var several = await Assert.ThrowsAsync<YouTubeTranscriptException>(
            () => client.Batches.CreateAsync(new CreateBatchOptions { Items = new[] { "https://youtu.be/jNQXAC9IVRw" }, Playlist = "PL1" }));
        var empty = await Assert.ThrowsAsync<YouTubeTranscriptException>(
            () => client.Batches.CreateAsync(new CreateBatchOptions { Items = Array.Empty<string>() }));

        Assert.All(new[] { none, several, empty }, ex =>
        {
            Assert.Equal("INVALID_REQUEST", ex.Code);
            Assert.Equal(0, ex.Status);
        });
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetSendsPagingAndParsesItems()
    {
        var handler = new FakeHandler().Json(200, """
            {"batch":{"id":"b1","status":"processing"},"items":[{"id":"i1","status":"failed","error":"No captions"}],"nextPageToken":"tok"}
            """);
        using var client = TestClient.Create(handler);

        var page = await client.Batches.GetAsync("b1", 50, "abc");

        Assert.Equal("https://api.test/v1/batch/b1?maxResults=50&pageToken=abc", handler.Requests[0].Uri.AbsoluteUri);
        Assert.Equal("tok", page.NextPageToken);
        Assert.Equal("No captions", page.Items[0].Error);
    }

    [Fact]
    public async Task WaitPollsUntilCompletedAndReturnsTheLastAnswer()
    {
        var handler = new FakeHandler().Json(200, Page("pending")).Json(200, Page("processing")).Json(200, Page("completed"));
        using var client = TestClient.Create(handler);

        var page = await client.Batches.WaitAsync("b1", Fast());

        Assert.Equal("completed", page.Batch.Status);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task WaitReturnsOnFailedToo()
    {
        var handler = new FakeHandler().Json(200, Page("failed"));
        using var client = TestClient.Create(handler);

        var page = await client.Batches.WaitAsync("b1", Fast());

        Assert.Equal("failed", page.Batch.Status);
    }

    [Fact]
    public async Task WaitKeepsPollingThroughA429()
    {
        var handler = new FakeHandler()
            .Json(429, """{"error":{"code":"RATE_LIMITED","message":"x"}}""", ("Retry-After", "0"))
            .Json(200, Page("completed"));
        using var client = TestClient.Create(handler, maxRetries: 0);

        var page = await client.Batches.WaitAsync("b1", Fast());

        Assert.Equal("completed", page.Batch.Status);
    }

    [Fact]
    public async Task WaitThrowsTimeout()
    {
        var handler = new FakeHandler();
        for (var i = 0; i < 200; i++) handler.Json(200, Page("processing"));
        using var client = TestClient.Create(handler);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Batches.WaitAsync("b1", Fast(TimeSpan.FromMilliseconds(80))));

        Assert.Equal("TIMEOUT", ex.Code);
    }

    [Fact]
    public async Task ExportReturnsBytesAndSendsOptions()
    {
        var zip = new byte[] { 0x50, 0x4B, 0x03, 0x04, 0xFF, 0x00 };
        var handler = new FakeHandler().Enqueue((_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(zip),
        }));
        using var client = TestClient.Create(handler);

        var bytes = await client.Batches.ExportAsync("b1", new ExportOptions { Files = "srt", Timestamps = false });

        Assert.Equal(zip, bytes);
        Assert.Equal("https://api.test/v1/batch/b1/export?format=zip&files=srt&timestamps=false", handler.Requests[0].Uri.AbsoluteUri);
    }

    [Fact]
    public async Task RetryParsesTheResultAndDeleteRemoves()
    {
        var handler = new FakeHandler()
            .Json(200, $$"""{"batch":{{BatchJson}},"retried":1,"credits":2}""")
            .Json(200, """{"removed":true}""");
        using var client = TestClient.Create(handler);

        var retried = await client.Batches.RetryAsync("b1");
        var removed = await client.Batches.DeleteAsync("b1");

        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("https://api.test/v1/batch/b1/retry", handler.Requests[0].Uri.ToString());
        Assert.Equal(1, retried.Retried);
        Assert.Equal(2, retried.Credits);
        Assert.Equal("b1", retried.Batch.Id);
        Assert.Equal(HttpMethod.Delete, handler.Requests[1].Method);
        Assert.Equal("https://api.test/v1/library/batches/b1", handler.Requests[1].Uri.ToString());
        Assert.True(removed.Removed);
    }
}
