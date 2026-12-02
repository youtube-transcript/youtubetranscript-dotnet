using System.Net;
using System.Text;

namespace YouTubeTranscriptNet.Tests;

internal sealed record Recorded(HttpMethod Method, Uri Uri, HttpRequestMessage Request, string? Body)
{
    public string? Header(string name) =>
        Request.Headers.TryGetValues(name, out var v) ? string.Join(",", v)
        : Request.Content?.Headers.TryGetValues(name, out var c) == true ? string.Join(",", c) : null;
}

/// <summary>A scripted <see cref="HttpMessageHandler"/>: every request takes the next answer from the queue.</summary>
internal sealed class FakeHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _answers = new();
    public List<Recorded> Requests { get; } = new();

    public FakeHandler Enqueue(HttpResponseMessage response) => Enqueue((_, _) => Task.FromResult(response));

    public FakeHandler Enqueue(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
    {
        _answers.Enqueue(answer);
        return this;
    }

    public FakeHandler Json(int status, string json, params (string Name, string Value)[] headers) =>
        Enqueue(Reply(status, json, "application/json", headers));

    public FakeHandler Throw(Exception ex) => Enqueue((_, _) => throw ex);

    public static HttpResponseMessage Reply(int status, string body, string contentType = "application/json", params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, contentType),
        };
        foreach (var (name, value) in headers) response.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new Recorded(request.Method, request.RequestUri!, request, body));
        if (_answers.Count == 0) throw new InvalidOperationException("FakeHandler: no answer queued for " + request.Method + " " + request.RequestUri);
        return await _answers.Dequeue()(request, cancellationToken);
    }
}

internal static class TestClient
{
    public const string BaseUrl = "https://api.test";

    /// <summary>A client on a fake handler. Retry waits are recorded in <paramref name="sleeps"/> and do not really wait.</summary>
    public static YouTubeTranscriptClient Create(
        FakeHandler handler,
        List<TimeSpan>? sleeps = null,
        int maxRetries = 2,
        TimeSpan? timeout = null)
    {
        var options = new YouTubeTranscriptClientOptions
        {
            ApiKey = "ytt_test_key",
            BaseUrl = BaseUrl,
            MaxRetries = maxRetries,
            Timeout = timeout ?? TimeSpan.FromSeconds(60),
            Sleep = (delay, _) =>
            {
                sleeps?.Add(delay);
                return Task.CompletedTask;
            },
        };
        return new YouTubeTranscriptClient(options, new HttpClient(handler));
    }

    public const string SuccessJson = """
        {"status":"success","jobId":"11111111-1111-1111-1111-111111111111","cached":false,"language":"en","format":"json",
         "lengthSeconds":19,"lengthText":"0:19","futureField":{"a":1},
         "transcript":{"platform":"youtube","externalId":"jNQXAC9IVRw","lang":"en","origin":"original","title":"Me at the zoo",
         "channel":"jawed","durationSec":19,"segments":[{"text":"Alright","start":1.2,"duration":2.5}]}}
        """;

    public const string JobId = "22222222-2222-2222-2222-222222222222";
    public static string Pending(string status = "pending") => $$"""{"status":"{{status}}","jobId":"{{JobId}}","stage":"queued"}""";
}
