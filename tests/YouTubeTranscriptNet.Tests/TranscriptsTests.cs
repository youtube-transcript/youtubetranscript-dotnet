using System.Text.Json;
using Xunit;

namespace YouTubeTranscriptNet.Tests;

public class TranscriptsTests
{
    private static GetOptions Fast(TimeSpan? timeout = null) => new()
    {
        PollInterval = TimeSpan.FromMilliseconds(5),
        Timeout = timeout ?? TimeSpan.FromSeconds(5),
    };

    [Fact]
    public async Task GetReturnsImmediatelyOn200AndSendsTheRequestBody()
    {
        var handler = new FakeHandler().Json(200, TestClient.SuccessJson);
        using var client = TestClient.Create(handler);

        var result = await client.Transcripts.GetAsync(
            "https://youtu.be/jNQXAC9IVRw",
            new GetOptions { Language = "en", Format = "json", IncludeTimestamp = false, SendMetadata = true, ConfirmCredits = true });

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.test/v1/transcript", request.Uri.ToString());
        using var body = JsonDocument.Parse(request.Body!);
        var root = body.RootElement;
        Assert.Equal("https://youtu.be/jNQXAC9IVRw", root.GetProperty("url").GetString());
        Assert.Equal(10000, root.GetProperty("waitMs").GetInt32());
        Assert.Equal("en", root.GetProperty("language").GetString());
        Assert.Equal("json", root.GetProperty("format").GetString());
        Assert.False(root.GetProperty("includeTimestamp").GetBoolean());
        Assert.True(root.GetProperty("sendMetadata").GetBoolean());
        Assert.True(root.GetProperty("confirmCredits").GetBoolean());

        Assert.True(result.IsSuccess);
        Assert.Equal("en", result.Language);
        Assert.Equal(19, result.LengthSeconds);
        Assert.Equal("0:19", result.LengthText);
        Assert.False(result.Cached);
        var transcript = result.Transcript!;
        Assert.Equal("jNQXAC9IVRw", transcript.ExternalId);
        Assert.Equal("original", transcript.Origin);
        Assert.Equal("Me at the zoo", transcript.Title);
        Assert.Equal(1.2, transcript.Segments[0].Start);
        Assert.Equal("Alright", transcript.Segments[0].Text);
    }

    [Fact]
    public async Task GetOmitsOptionsThatWereNotGiven()
    {
        var handler = new FakeHandler().Json(200, TestClient.SuccessJson);
        using var client = TestClient.Create(handler);

        await client.Transcripts.GetAsync("jNQXAC9IVRw");

        using var body = JsonDocument.Parse(handler.Requests[0].Body!);
        var names = body.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "url", "waitMs" }, names);
    }

    [Fact]
    public async Task GetPollsA202JobUntilSuccess()
    {
        var handler = new FakeHandler()
            .Json(202, TestClient.Pending())
            .Json(200, TestClient.Pending("processing"))
            .Json(200, TestClient.SuccessJson);
        using var client = TestClient.Create(handler);

        var result = await client.Transcripts.GetAsync("jNQXAC9IVRw", Fast());

        Assert.True(result.IsSuccess);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal($"https://api.test/v1/transcript/job/{TestClient.JobId}", handler.Requests[1].Uri.ToString());
        Assert.Equal($"https://api.test/v1/transcript/job/{TestClient.JobId}", handler.Requests[2].Uri.ToString());
    }

    [Fact]
    public async Task GetThrowsWithServerCodeWhenTheJobFails()
    {
        var handler = new FakeHandler()
            .Json(202, TestClient.Pending())
            .Json(200, $$$"""{"status":"failed","jobId":"{{{TestClient.JobId}}}","error":{"code":"NO_TRANSCRIPT","message":"No captions."}}""");
        using var client = TestClient.Create(handler);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Transcripts.GetAsync("jNQXAC9IVRw", Fast()));

        Assert.Equal("NO_TRANSCRIPT", ex.Code);
        Assert.Equal("No captions.", ex.Message);
        Assert.Equal(TestClient.JobId, ex.JobId);
    }

    [Fact]
    public async Task GetThrowsTranscriptFailedWhenTheJobHasNoErrorCode()
    {
        var handler = new FakeHandler()
            .Json(202, TestClient.Pending())
            .Json(200, $$"""{"status":"failed","jobId":"{{TestClient.JobId}}"}""");
        using var client = TestClient.Create(handler);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Transcripts.GetAsync("jNQXAC9IVRw", Fast()));

        Assert.Equal("TRANSCRIPT_FAILED", ex.Code);
    }

    [Fact]
    public async Task GetThrowsTimeoutWithJobIdWhenTheJobNeverFinishes()
    {
        var handler = new FakeHandler().Json(202, TestClient.Pending());
        for (var i = 0; i < 200; i++) handler.Json(200, TestClient.Pending("processing"));
        using var client = TestClient.Create(handler);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(
            () => client.Transcripts.GetAsync("jNQXAC9IVRw", Fast(TimeSpan.FromMilliseconds(80))));

        Assert.Equal("TIMEOUT", ex.Code);
        Assert.Equal(TestClient.JobId, ex.JobId);
        Assert.True(handler.Requests.Count >= 2);
    }

    [Fact]
    public async Task GetKeepsPollingThroughA429()
    {
        var handler = new FakeHandler()
            .Json(202, TestClient.Pending())
            .Json(429, """{"error":{"code":"RATE_LIMITED","message":"x"}}""", ("Retry-After", "0"))
            .Json(200, TestClient.SuccessJson);
        using var client = TestClient.Create(handler, maxRetries: 0);

        var result = await client.Transcripts.GetAsync("jNQXAC9IVRw", Fast());

        Assert.True(result.IsSuccess);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task GetStopsOnAHardErrorWhilePolling()
    {
        var handler = new FakeHandler()
            .Json(202, TestClient.Pending())
            .Json(404, """{"error":{"code":"NOT_FOUND","message":"No such job."}}""");
        using var client = TestClient.Create(handler);

        var ex = await Assert.ThrowsAsync<YouTubeTranscriptException>(() => client.Transcripts.GetAsync("jNQXAC9IVRw", Fast()));

        Assert.Equal("NOT_FOUND", ex.Code);
    }

    [Fact]
    public async Task SubmitReturnsAJobAsIsAndPostsOnce()
    {
        var handler = new FakeHandler().Json(202, TestClient.Pending());
        using var client = TestClient.Create(handler);

        var job = await client.Transcripts.SubmitAsync("jNQXAC9IVRw", new SubmitOptions { WaitMs = 0 });

        Assert.Single(handler.Requests);
        Assert.Equal("pending", job.Status);
        Assert.Equal(TestClient.JobId, job.JobId);
        Assert.Equal("queued", job.Stage);
        Assert.False(job.IsSuccess);
        using var body = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.Equal(0, body.RootElement.GetProperty("waitMs").GetInt32());
        Assert.NotNull(handler.Requests[0].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task SubmitOmitsWaitMsByDefault()
    {
        var handler = new FakeHandler().Json(200, TestClient.SuccessJson);
        using var client = TestClient.Create(handler);

        await client.Transcripts.SubmitAsync("jNQXAC9IVRw");

        using var body = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.False(body.RootElement.TryGetProperty("waitMs", out _));
    }

    [Fact]
    public async Task JobReturnsTheAnswerAsIs()
    {
        var handler = new FakeHandler().Json(200, TestClient.Pending("processing"));
        using var client = TestClient.Create(handler);

        var job = await client.Transcripts.JobAsync(TestClient.JobId);

        Assert.Equal("processing", job.Status);
    }

    [Fact]
    public async Task InfoSendsTheEscapedUrl()
    {
        var handler = new FakeHandler().Json(200, """
            {"platform":"youtube","externalId":"jNQXAC9IVRw","title":"Me at the zoo","lengthSeconds":19,"lengthText":"0:19",
             "availableLanguages":["en"],"captionTracks":[{"lang":"en","autoGenerated":false}],"chapters":[{"title":"Intro","start":0}]}
            """);
        using var client = TestClient.Create(handler);

        var info = await client.Transcripts.InfoAsync("https://www.youtube.com/watch?v=jNQXAC9IVRw");

        Assert.Equal(
            "https://api.test/v1/transcript/info?url=https%3A%2F%2Fwww.youtube.com%2Fwatch%3Fv%3DjNQXAC9IVRw",
            handler.Requests[0].Uri.AbsoluteUri);
        Assert.Equal("Me at the zoo", info.Title);
        Assert.Equal("en", info.AvailableLanguages[0]);
        Assert.False(info.CaptionTracks[0].AutoGenerated);
        Assert.Equal("Intro", info.Chapters[0].Title);
    }

    [Fact]
    public async Task ListBuildsTheQueryAndParsesThePage()
    {
        var handler = new FakeHandler().Json(200, """
            {"transcripts":[{"externalId":"jNQXAC9IVRw","lang":"en","title":"Me at the zoo","words":40,"starred":false}],
             "total":1,"page":2,"pageSize":5,"langs":["en"]}
            """);
        using var client = TestClient.Create(handler);

        var list = await client.Transcripts.ListAsync(new ListOptions { Q = "zoo", Lang = "en", Sort = "title", Page = 2, PageSize = 5 });

        Assert.Equal("https://api.test/v1/library/transcripts?q=zoo&lang=en&sort=title&page=2&pageSize=5", handler.Requests[0].Uri.AbsoluteUri);
        Assert.Equal(1, list.Total);
        Assert.Equal(2, list.Page);
        Assert.Equal("jNQXAC9IVRw", list.Transcripts[0].ExternalId);
        Assert.Equal(new[] { "en" }, list.Langs);
    }

    [Fact]
    public async Task ListWithoutOptionsSendsNoQuery()
    {
        var handler = new FakeHandler().Json(200, """{"transcripts":[],"total":0,"page":1,"pageSize":24,"langs":[]}""");
        using var client = TestClient.Create(handler);

        await client.Transcripts.ListAsync();

        Assert.Equal("https://api.test/v1/library/transcripts", handler.Requests[0].Uri.AbsoluteUri);
    }

    [Fact]
    public async Task DownloadReturnsTextAndSendsFormatAndLanguage()
    {
        const string srt = "1\n00:00:01,200 --> 00:00:03,700\nAlright\n";
        var handler = new FakeHandler().Enqueue(FakeHandler.Reply(200, srt, "application/x-subrip"));
        using var client = TestClient.Create(handler);

        var text = await client.Transcripts.DownloadAsync("jNQXAC9IVRw", "srt", "en");

        Assert.Equal(srt, text);
        Assert.Equal(
            "https://api.test/v1/library/transcripts/youtube/jNQXAC9IVRw/download?format=srt&language=en",
            handler.Requests[0].Uri.AbsoluteUri);
    }

    [Fact]
    public async Task DownloadDefaultsToTxtAndKeepsJsonAsAString()
    {
        var handler = new FakeHandler().Enqueue(FakeHandler.Reply(200, "hello")).Json(200, """{"a":1}""");
        using var client = TestClient.Create(handler);

        Assert.Equal("hello", await client.Transcripts.DownloadAsync("jNQXAC9IVRw"));
        Assert.Equal("""{"a":1}""", await client.Transcripts.DownloadAsync("jNQXAC9IVRw", "json"));
        Assert.EndsWith("/download?format=txt", handler.Requests[0].Uri.AbsoluteUri);
    }

    [Fact]
    public async Task DeleteSendsTheLanguageAndReturnsRemoved()
    {
        var handler = new FakeHandler().Json(200, """{"removed":true}""");
        using var client = TestClient.Create(handler);

        var result = await client.Transcripts.DeleteAsync("jNQXAC9IVRw", "en");

        Assert.True(result.Removed);
        Assert.Equal(HttpMethod.Delete, handler.Requests[0].Method);
        Assert.Equal("https://api.test/v1/library/transcripts/youtube/jNQXAC9IVRw?language=en", handler.Requests[0].Uri.AbsoluteUri);
    }
}
