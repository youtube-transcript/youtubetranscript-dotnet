using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace YouTubeTranscriptNet;

/// <summary>Batches. Reach it as <c>client.Batches</c>.</summary>
public sealed class BatchesApi
{
    private readonly YouTubeTranscriptClient _client;

    internal BatchesApi(YouTubeTranscriptClient client) => _client = client;

    /// <summary>
    /// Creates a batch from <c>Items</c> (video links), a <c>Playlist</c> or a <c>Channel</c> (exactly one).
    /// Never retried automatically: a retry could be charged twice.
    /// </summary>
    /// <exception cref="YouTubeTranscriptException"><c>INVALID_REQUEST</c> (status 0, nothing sent) when none or several sources are given.</exception>
    public async Task<Batch> CreateAsync(CreateBatchOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var hasItems = options.Items is { Count: > 0 };
        var sources = (hasItems ? 1 : 0) + (string.IsNullOrWhiteSpace(options.Playlist) ? 0 : 1) + (string.IsNullOrWhiteSpace(options.Channel) ? 0 : 1);
        if (sources != 1)
        {
            throw new YouTubeTranscriptException(
                "INVALID_REQUEST", "Give exactly one of Items, Playlist or Channel.");
        }

        var body = Json.Serialize(new Dictionary<string, object?>
        {
            ["items"] = hasItems ? options.Items!.Select(url => new Dictionary<string, string> { ["url"] = url }).ToList() : null,
            ["playlist"] = string.IsNullOrWhiteSpace(options.Playlist) ? null : options.Playlist,
            ["channel"] = string.IsNullOrWhiteSpace(options.Channel) ? null : options.Channel,
            ["language"] = options.Language,
            ["limit"] = options.Limit,
            ["name"] = options.Name,
        });

        var response = await _client.SendAsync(
            HttpMethod.Post, "/v1/batch", null, body, retry: false, idempotencyKey: null, cancellationToken).ConfigureAwait(false);
        return UnwrapBatch(response.Body);
    }

    /// <summary>Reads a batch with one page of its items.</summary>
    public async Task<BatchPage> GetAsync(string batchId, int? maxResults = null, string? pageToken = null, CancellationToken cancellationToken = default)
    {
        var query = new[]
        {
            YouTubeTranscriptClient.Q("maxResults", maxResults?.ToString(CultureInfo.InvariantCulture)),
            YouTubeTranscriptClient.Q("pageToken", pageToken),
        };
        var response = await _client.GetAsync("/v1/batch/" + YouTubeTranscriptClient.Esc(batchId), query, cancellationToken).ConfigureAwait(false);
        return Json.Parse<BatchPage>(response.Body);
    }

    /// <summary>
    /// Polls the batch until its status is <c>completed</c> or <c>failed</c> and returns the last answer.
    /// A 429 while polling waits for <c>Retry-After</c> and goes on.
    /// </summary>
    /// <exception cref="YouTubeTranscriptException"><c>TIMEOUT</c> when the batch is still running after <see cref="WaitOptions.Timeout"/>.</exception>
    public async Task<BatchPage> WaitAsync(string batchId, WaitOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new WaitOptions();
        var clock = Stopwatch.StartNew();

        while (true)
        {
            TimeSpan pause = options.PollInterval;
            try
            {
                var page = await GetAsync(batchId, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (page.Batch.Status is "completed" or "failed") return page;
            }
            catch (YouTubeTranscriptException ex) when (ex.Status == 429)
            {
                pause = TimeSpan.FromSeconds(Math.Min(ex.RetryAfter ?? options.PollInterval.TotalSeconds, 60));
            }

            var remaining = options.Timeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                throw new YouTubeTranscriptException(
                    "TIMEOUT", $"Batch {batchId} was still running after {options.Timeout.TotalSeconds:0.###} seconds.");
            }

            await Task.Delay(pause < remaining ? pause : remaining, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Exports the batch. Returns the raw bytes (a zip by default).</summary>
    public async Task<byte[]> ExportAsync(string batchId, ExportOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new ExportOptions();
        var query = new[]
        {
            YouTubeTranscriptClient.Q("format", options.Format ?? "zip"),
            YouTubeTranscriptClient.Q("files", options.Files),
            YouTubeTranscriptClient.Q("timestamps", options.Timestamps is { } t ? (t ? "true" : "false") : null),
        };
        var response = await _client.GetAsync($"/v1/batch/{YouTubeTranscriptClient.Esc(batchId)}/export", query, cancellationToken).ConfigureAwait(false);
        return response.Body;
    }

    /// <summary>Runs the failed items of a finished batch again. Never retried automatically.</summary>
    public async Task<BatchRetryResult> RetryAsync(string batchId, CancellationToken cancellationToken = default)
    {
        var response = await _client.SendAsync(
            HttpMethod.Post, $"/v1/batch/{YouTubeTranscriptClient.Esc(batchId)}/retry", null, null,
            retry: false, idempotencyKey: null, cancellationToken).ConfigureAwait(false);
        return Json.Parse<BatchRetryResult>(response.Body);
    }

    /// <summary>Deletes a batch from your library.</summary>
    public async Task<RemovedResult> DeleteAsync(string batchId, CancellationToken cancellationToken = default)
    {
        var response = await _client.SendAsync(
            HttpMethod.Delete, "/v1/library/batches/" + YouTubeTranscriptClient.Esc(batchId), null, null,
            retry: true, idempotencyKey: null, cancellationToken).ConfigureAwait(false);
        return Json.Parse<RemovedResult>(response.Body);
    }

    private sealed class BatchEnvelope : ApiObject
    {
        public Batch Batch { get; init; } = new();
    }

    private static Batch UnwrapBatch(byte[] body)
    {
        var envelope = Json.Parse<BatchEnvelope>(body);
        if (envelope.Raw.ValueKind == JsonValueKind.Object && envelope.Raw.TryGetProperty("batch", out var raw))
        {
            envelope.Batch.Raw = raw.Clone();
        }

        return envelope.Batch;
    }
}
