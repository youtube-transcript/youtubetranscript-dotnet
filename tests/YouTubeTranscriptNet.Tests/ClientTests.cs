using System.Net;
using System.Text.Json;
using Xunit;

namespace YouTubeTranscriptNet.Tests;

// Tests that read or change process environment variables must not run beside each other.
[Collection("env")]
public class ClientTests
{
    [Fact]
    public async Task SendsAuthUserAgentAndAcceptOnEveryRequest()
    {
        var handler = new FakeHandler().Json(200, """{"credits":{"balance":0,"available":3}}""");
        using var client = TestClient.Create(handler);

        await client.Account.UsageAsync();

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.test/v1/usage", request.Uri.ToString());
        Assert.Equal("Bearer ytt_test_key", request.Header("Authorization"));
        Assert.Equal("youtubetranscript-net-csharp/0.1.1", request.Header("User-Agent"));
        Assert.Equal("application/json", request.Header("Accept"));
        Assert.Null(request.Header("Content-Type"));
    }

    [Fact]
    public async Task PostSendsJsonContentType()
    {
        var handler = new FakeHandler().Json(200, TestClient.SuccessJson);
        using var client = TestClient.Create(handler);

        await client.Transcripts.SubmitAsync("jNQXAC9IVRw");

        Assert.Equal("application/json", handler.Requests[0].Header("Content-Type"));
    }

    [Fact]
    public void TrailingSlashOfBaseUrlIsRemoved()
    {
        var handler = new FakeHandler().Json(200, "{}");
        using var client = new YouTubeTranscriptClient(
            new YouTubeTranscriptClientOptions { ApiKey = "k", BaseUrl = "https://api.test///" }, new HttpClient(handler));

        client.Account.UsageAsync().GetAwaiter().GetResult();

        Assert.Equal("https://api.test/v1/usage", handler.Requests[0].Uri.ToString());
    }

    [Fact]
    public void BaseUrlAndKeyComeFromEnvironmentWhenNotGiven()
    {
        var savedKey = Environment.GetEnvironmentVariable("YTT_API_KEY");
        var savedUrl = Environment.GetEnvironmentVariable("YTT_BASE_URL");
        try
        {
            Environment.SetEnvironmentVariable("YTT_API_KEY", "ytt_from_env");
            Environment.SetEnvironmentVariable("YTT_BASE_URL", "http://127.0.0.1:9/");
            var handler = new FakeHandler().Json(200, "{}");
            using var client = new YouTubeTranscriptClient(httpClient: new HttpClient(handler));

            client.Account.UsageAsync().GetAwaiter().GetResult();

            Assert.Equal("http://127.0.0.1:9/v1/usage", handler.Requests[0].Uri.ToString());
            Assert.Equal("Bearer ytt_from_env", handler.Requests[0].Header("Authorization"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("YTT_API_KEY", savedKey);
            Environment.SetEnvironmentVariable("YTT_BASE_URL", savedUrl);
        }
    }

    [Fact]
    public void MissingKeyThrowsApiKeyRequired()
    {
        var saved = Environment.GetEnvironmentVariable("YTT_API_KEY");
        try
        {
            Environment.SetEnvironmentVariable("YTT_API_KEY", null);
            var handler = new FakeHandler();

            var ex = Assert.Throws<YouTubeTranscriptException>(() => new YouTubeTranscriptClient(httpClient: new HttpClient(handler)));

            Assert.Equal("API_KEY_REQUIRED", ex.Code);
            Assert.Equal(0, ex.Status);
            Assert.Empty(handler.Requests);
        }
        finally
        {
            Environment.SetEnvironmentVariable("YTT_API_KEY", saved);
        }
    }

    [Fact]
    public async Task ServerErrorBodyMapsToException()
    {
        var handler = new FakeHandler().Json(404,
            """{"error":{"code":"LANGUAGE_NOT_AVAILABLE","message":"No such language.","availableLanguages":["en","de"]}}""",
            ("X-Request-Id", "req-123"));
        using var client = TestClient.Create(handler);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Transcripts.GetAsync("jNQXAC9IVRw"));

        Assert.Equal(404, ex.Status);
        Assert.Equal("LANGUAGE_NOT_AVAILABLE", ex.Code);
        Assert.Equal("No such language.", ex.Message);
        Assert.Equal("req-123", ex.RequestId);
        Assert.Null(ex.RetryAfter);
        Assert.False(ex.Retryable);
        Assert.NotNull(ex.Details);
        Assert.Equal("de", ex.Details!.Value.GetProperty("availableLanguages")[1].GetString());
        Assert.Single(handler.Requests); // 404 is not retried
    }

    [Fact]
    public async Task RateLimitCarriesRetryAfterAndIsRetryable()
    {
        var handler = new FakeHandler().Json(429, """{"error":{"code":"RATE_LIMITED","message":"Slow down."}}""", ("Retry-After", "7"));
        using var client = TestClient.Create(handler, maxRetries: 0);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Account.UsageAsync());

        Assert.Equal(429, ex.Status);
        Assert.Equal("RATE_LIMITED", ex.Code);
        Assert.Equal(7, ex.RetryAfter);
        Assert.True(ex.Retryable);
    }

    [Fact]
    public async Task NonJsonErrorUsesHttpStatusCode()
    {
        var handler = new FakeHandler().Enqueue(FakeHandler.Reply(502, "<html>Bad gateway</html>", "text/html"));
        using var client = TestClient.Create(handler, maxRetries: 0);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Account.UsageAsync());

        Assert.Equal("HTTP_502", ex.Code);
        Assert.Equal(502, ex.Status);
        Assert.True(ex.Retryable);
        Assert.Contains("Bad gateway", ex.Message);
    }

    [Fact]
    public async Task JsonWithoutErrorObjectUsesHttpStatusCode()
    {
        var handler = new FakeHandler().Json(418, """{"hello":"world"}""");
        using var client = TestClient.Create(handler);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Account.UsageAsync());

        Assert.Equal("HTTP_418", ex.Code);
        Assert.False(ex.Retryable);
    }

    [Fact]
    public async Task NetworkFailureIsNetworkErrorAndRetryable()
    {
        var handler = new FakeHandler().Throw(new HttpRequestException("connection refused"));
        using var client = TestClient.Create(handler, maxRetries: 0);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Account.UsageAsync());

        Assert.Equal("NETWORK_ERROR", ex.Code);
        Assert.Equal(0, ex.Status);
        Assert.True(ex.Retryable);
        Assert.IsType<HttpRequestException>(ex.InnerException);
    }

    [Fact]
    public async Task RequestTimeoutIsTimeoutErrorAndNotRetryable()
    {
        var handler = new FakeHandler().Enqueue(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return FakeHandler.Reply(200, "{}");
        });
        var sleeps = new List<TimeSpan>();
        using var client = TestClient.Create(handler, sleeps, timeout: TimeSpan.FromMilliseconds(100));

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Account.UsageAsync());

        Assert.Equal("TIMEOUT", ex.Code);
        Assert.Equal(0, ex.Status);
        Assert.False(ex.Retryable);
        Assert.Single(handler.Requests);
        Assert.Empty(sleeps);
    }

    [Fact]
    public async Task CallerCancellationIsNotWrapped()
    {
        var handler = new FakeHandler().Enqueue(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return FakeHandler.Reply(200, "{}");
        });
        using var client = TestClient.Create(handler);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Account.UsageAsync(cts.Token));
    }

    [Fact]
    public async Task RawKeepsUnmodelledFields()
    {
        var handler = new FakeHandler().Json(200, TestClient.SuccessJson);
        using var client = TestClient.Create(handler);

        var result = await client.Transcripts.SubmitAsync("jNQXAC9IVRw");

        Assert.Equal(1, result.Raw.GetProperty("futureField").GetProperty("a").GetInt32());
        Assert.Equal(JsonValueKind.Object, result.Raw.ValueKind);
    }
}

[CollectionDefinition("env", DisableParallelization = true)]
public class EnvCollection;
