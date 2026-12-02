using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace YouTubeTranscriptNet;

/// <summary>
/// Client for the YouTubeTranscript.net API. Thread-safe; create one and reuse it.
/// </summary>
public sealed class YouTubeTranscriptClient : IDisposable
{
    public const string Version = "0.1.0";
    public const string DefaultBaseUrl = "https://api.youtubetranscript.net";

    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(60);

    private readonly string _apiKey;
    private readonly string _baseUrl;
    private readonly TimeSpan _timeout;
    private readonly int _maxRetries;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<TimeSpan, CancellationToken, Task> _sleep;

    /// <summary>
    /// Creates a client. Without an API key in <paramref name="options"/> or in the
    /// <c>YTT_API_KEY</c> environment variable it throws <c>API_KEY_REQUIRED</c> (no request is sent).
    /// </summary>
    /// <param name="options">Optional settings.</param>
    /// <param name="httpClient">Your own <see cref="HttpClient"/> (tests, DI). It is not disposed by the SDK and its headers are left untouched.</param>
    public YouTubeTranscriptClient(YouTubeTranscriptClientOptions? options = null, HttpClient? httpClient = null)
    {
        options ??= new YouTubeTranscriptClientOptions();

        var apiKey = FirstNonEmpty(options.ApiKey, Environment.GetEnvironmentVariable("YTT_API_KEY"));
        if (apiKey is null)
        {
            throw new YouTubeTranscriptException(
                "API_KEY_REQUIRED",
                "No API key. Pass ApiKey in the client options or set the YTT_API_KEY environment variable.");
        }

        if (options.MaxRetries < 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxRetries must not be negative.");
        if (options.Timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "Timeout must be positive.");

        _apiKey = apiKey;
        _baseUrl = (FirstNonEmpty(options.BaseUrl, Environment.GetEnvironmentVariable("YTT_BASE_URL")) ?? DefaultBaseUrl).TrimEnd('/');
        _timeout = options.Timeout;
        _maxRetries = options.MaxRetries;
        _sleep = options.Sleep ?? ((delay, ct) => Task.Delay(delay, ct));

        if (httpClient is null)
        {
            // The SDK enforces the timeout per request itself.
            _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            _ownsHttp = true;
        }
        else
        {
            _http = httpClient;
        }

        Transcripts = new TranscriptsApi(this);
        Batches = new BatchesApi(this);
        Account = new AccountApi(this);
    }

    public TranscriptsApi Transcripts { get; }
    public BatchesApi Batches { get; }
    public AccountApi Account { get; }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    // ---------------------------------------------------------------- HTTP core

    internal sealed record ApiResponse(int Status, byte[] Body);

    /// <summary>
    /// Sends a request. When <paramref name="retry"/> is true, retryable failures are retried up to
    /// MaxRetries times; the same body (and Idempotency-Key) is sent each time.
    /// </summary>
    internal async Task<ApiResponse> SendAsync(
        HttpMethod method,
        string path,
        IEnumerable<KeyValuePair<string, string?>>? query,
        string? jsonBody,
        bool retry,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var url = BuildUrl(path, query);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await SendOnceAsync(method, url, jsonBody, idempotencyKey, cancellationToken).ConfigureAwait(false);
            }
            catch (YouTubeTranscriptException ex) when (retry && ex.Retryable && attempt < _maxRetries)
            {
                await _sleep(RetryDelay(ex, attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal static TimeSpan RetryDelay(YouTubeTranscriptException ex, int attempt)
    {
        if (ex.RetryAfter is { } seconds)
        {
            var wait = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return wait > MaxRetryAfter ? MaxRetryAfter : wait;
        }

        var backoff = TimeSpan.FromSeconds(0.5 * Math.Pow(2, attempt));
        var jitter = TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * 250);
        return backoff + jitter;
    }

    private async Task<ApiResponse> SendOnceAsync(
        HttpMethod method,
        string url,
        string? jsonBody,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _apiKey);
        request.Headers.TryAddWithoutValidation("User-Agent", "youtubetranscript-net-csharp/" + Version);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (idempotencyKey is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        if (jsonBody is not null)
        {
            request.Content = new StringContent(jsonBody, new UTF8Encoding(false));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        HttpResponseMessage response;
        byte[] body;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            try
            {
                body = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new YouTubeTranscriptException("TIMEOUT", $"The request timed out after {_timeout.TotalSeconds:0.###} seconds.");
        }
        catch (HttpRequestException ex)
        {
            throw new YouTubeTranscriptException("NETWORK_ERROR", ex.Message, innerException: ex);
        }
        catch (IOException ex)
        {
            throw new YouTubeTranscriptException("NETWORK_ERROR", ex.Message, innerException: ex);
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            if (status is >= 200 and < 300) return new ApiResponse(status, body);
            throw ErrorFromResponse(status, body, response);
        }
    }

    private static YouTubeTranscriptException ErrorFromResponse(int status, byte[] body, HttpResponseMessage response)
    {
        var requestId = response.Headers.TryGetValues("X-Request-Id", out var ids) ? ids.FirstOrDefault() : null;
        double? retryAfter = null;
        var ra = response.Headers.RetryAfter;
        if (ra?.Delta is { } delta) retryAfter = delta.TotalSeconds;
        else if (ra?.Date is { } date) retryAfter = Math.Max(0, (date - DateTimeOffset.UtcNow).TotalSeconds);

        var text = Encoding.UTF8.GetString(body);
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.Object)
            {
                var code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                var message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                return new YouTubeTranscriptException(
                    string.IsNullOrEmpty(code) ? "HTTP_" + status : code!,
                    message ?? DefaultMessage(status, response),
                    status, requestId, retryAfter, error.Clone());
            }
        }
        catch (JsonException)
        {
            // Not JSON: fall through to the HTTP_<status> error.
        }

        var snippet = text.Length > 200 ? text[..200] : text;
        return new YouTubeTranscriptException(
            "HTTP_" + status,
            string.IsNullOrWhiteSpace(snippet) ? DefaultMessage(status, response) : snippet.Trim(),
            status, requestId, retryAfter);
    }

    private static string DefaultMessage(int status, HttpResponseMessage response) =>
        string.IsNullOrEmpty(response.ReasonPhrase) ? $"HTTP {status}" : $"HTTP {status} {response.ReasonPhrase}";

    // ---------------------------------------------------------------- helpers

    internal Task<ApiResponse> GetAsync(string path, IEnumerable<KeyValuePair<string, string?>>? query, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, path, query, null, retry: true, idempotencyKey: null, ct);

    internal static string Esc(string value) => Uri.EscapeDataString(value);

    internal static KeyValuePair<string, string?> Q(string key, string? value) => new(key, value);

    private string BuildUrl(string path, IEnumerable<KeyValuePair<string, string?>>? query)
    {
        var sb = new StringBuilder(_baseUrl).Append(path);
        var first = true;
        if (query is not null)
        {
            foreach (var (key, value) in query)
            {
                if (value is null) continue;
                sb.Append(first ? '?' : '&').Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
                first = false;
            }
        }

        return sb.ToString();
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
