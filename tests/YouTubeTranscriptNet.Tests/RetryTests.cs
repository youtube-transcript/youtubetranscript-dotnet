using Xunit;

namespace YouTubeTranscriptNet.Tests;

public class RetryTests
{
    private const string Err503 = """{"error":{"code":"UNAVAILABLE","message":"Try later."}}""";
    private const string Usage = """{"credits":{"balance":1,"available":4}}""";

    [Fact]
    public async Task GetIsRetriedUntilSuccess()
    {
        var handler = new FakeHandler().Json(503, Err503).Json(503, Err503).Json(200, Usage);
        var sleeps = new List<TimeSpan>();
        using var client = TestClient.Create(handler, sleeps);

        var usage = await client.Account.UsageAsync();

        Assert.Equal(4, usage.Credits.Available);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(2, sleeps.Count);
    }

    [Fact]
    public async Task GivesUpAfterMaxRetriesAndThrowsLastError()
    {
        var handler = new FakeHandler().Json(503, Err503).Json(503, Err503).Json(503, Err503).Json(200, Usage);
        using var client = TestClient.Create(handler, maxRetries: 2);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Account.UsageAsync());

        Assert.Equal(503, ex.Status);
        Assert.Equal(3, handler.Requests.Count); // 1 + 2 retries
    }

    [Fact]
    public async Task MaxRetriesZeroSendsOnce()
    {
        var handler = new FakeHandler().Json(503, Err503).Json(200, Usage);
        using var client = TestClient.Create(handler, maxRetries: 0);

        await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Account.UsageAsync());

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task NonRetryableStatusIsNotRetried()
    {
        var handler = new FakeHandler().Json(400, """{"error":{"code":"INVALID_VIDEO","message":"Bad video."}}""").Json(200, Usage);
        using var client = TestClient.Create(handler);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Transcripts.InfoAsync("x"));

        Assert.Equal("INVALID_VIDEO", ex.Code);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task RetryAfterIsUsedAndCappedAtSixtySeconds()
    {
        var handler = new FakeHandler()
            .Json(429, """{"error":{"code":"RATE_LIMITED","message":"x"}}""", ("Retry-After", "3"))
            .Json(429, """{"error":{"code":"RATE_LIMITED","message":"x"}}""", ("Retry-After", "120"))
            .Json(200, Usage);
        var sleeps = new List<TimeSpan>();
        using var client = TestClient.Create(handler, sleeps);

        await client.Account.UsageAsync();

        Assert.Equal(new[] { TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(60) }, sleeps);
    }

    [Fact]
    public async Task BackoffIsHalfSecondTimesTwoToTheNPlusUpTo250msJitter()
    {
        var handler = new FakeHandler().Json(500, Err503).Json(500, Err503).Json(200, Usage);
        var sleeps = new List<TimeSpan>();
        using var client = TestClient.Create(handler, sleeps);

        await client.Account.UsageAsync();

        Assert.Equal(2, sleeps.Count);
        Assert.InRange(sleeps[0].TotalMilliseconds, 500, 750);
        Assert.InRange(sleeps[1].TotalMilliseconds, 1000, 1250);
    }

    [Fact]
    public async Task DeleteIsRetried()
    {
        var handler = new FakeHandler().Json(502, Err503).Json(200, """{"removed":true}""");
        using var client = TestClient.Create(handler);

        var result = await client.Transcripts.DeleteAsync("jNQXAC9IVRw");

        Assert.True(result.Removed);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.Equal(HttpMethod.Delete, r.Method));
    }

    [Fact]
    public async Task NetworkErrorIsRetried()
    {
        var handler = new FakeHandler().Throw(new HttpRequestException("reset")).Json(200, Usage);
        using var client = TestClient.Create(handler);

        await client.Account.UsageAsync();

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task TranscriptPostIsRetriedWithTheSameIdempotencyKey()
    {
        var handler = new FakeHandler().Json(500, Err503).Json(429, Err503, ("Retry-After", "1")).Json(200, TestClient.SuccessJson);
        using var client = TestClient.Create(handler);

        var result = await client.Transcripts.GetAsync("jNQXAC9IVRw");

        Assert.True(result.IsSuccess);
        Assert.Equal(3, handler.Requests.Count);
        var keys = handler.Requests.Select(r => r.Header("Idempotency-Key")).ToList();
        Assert.NotNull(keys[0]);
        Assert.True(Guid.TryParse(keys[0], out var guid));
        Assert.Equal(4, guid.ToString()[14] - '0'); // UUID v4
        Assert.All(keys, k => Assert.Equal(keys[0], k));
        Assert.All(handler.Requests, r => Assert.Equal(handler.Requests[0].Body, r.Body));
    }

    [Fact]
    public async Task EachTranscriptCallGetsItsOwnIdempotencyKey()
    {
        var handler = new FakeHandler().Json(200, TestClient.SuccessJson).Json(200, TestClient.SuccessJson);
        using var client = TestClient.Create(handler);

        await client.Transcripts.GetAsync("jNQXAC9IVRw");
        await client.Transcripts.GetAsync("jNQXAC9IVRw");

        Assert.NotEqual(handler.Requests[0].Header("Idempotency-Key"), handler.Requests[1].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task CallerSuppliedIdempotencyKeyIsSent()
    {
        var handler = new FakeHandler().Json(200, TestClient.SuccessJson);
        using var client = TestClient.Create(handler);

        await client.Transcripts.SubmitAsync("jNQXAC9IVRw", new SubmitOptions { IdempotencyKey = "my-key" });

        Assert.Equal("my-key", handler.Requests[0].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task BatchCreateIsNeverRetried()
    {
        var handler = new FakeHandler().Json(503, Err503).Json(200, "{}");
        using var client = TestClient.Create(handler);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(
            () => client.Batches.CreateAsync(new CreateBatchOptions { Items = new[] { "https://youtu.be/9bZkp7q19f0" } }));

        Assert.Equal(503, ex.Status);
        Assert.Single(handler.Requests);
        Assert.Null(handler.Requests[0].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task BatchRetryIsNeverRetried()
    {
        var handler = new FakeHandler().Json(429, Err503, ("Retry-After", "1")).Json(200, "{}");
        using var client = TestClient.Create(handler);

        await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Batches.RetryAsync("b1"));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task BatchGetExportAndDeleteAreRetried()
    {
        var handler = new FakeHandler()
            .Json(503, Err503).Json(200, """{"batch":{"id":"b1","status":"completed"},"items":[]}""")
            .Json(503, Err503).Enqueue(FakeHandler.Reply(200, "PKzip", "application/zip"))
            .Json(503, Err503).Json(200, """{"removed":true}""");
        using var client = TestClient.Create(handler);

        await client.Batches.GetAsync("b1");
        await client.Batches.ExportAsync("b1");
        await client.Batches.DeleteAsync("b1");

        Assert.Equal(6, handler.Requests.Count);
    }
}
