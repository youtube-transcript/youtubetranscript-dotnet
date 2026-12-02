using System.Diagnostics;
using System.Text;

namespace YouTubeTranscriptNet;

/// <summary>Transcripts and the transcript library. Reach it as <c>client.Transcripts</c>.</summary>
public sealed class TranscriptsApi
{
    private readonly YouTubeTranscriptClient _client;

    internal TranscriptsApi(YouTubeTranscriptClient client) => _client = client;

    /// <summary>
    /// Gets a transcript and waits for it: sends <c>POST /v1/transcript</c> (with an Idempotency-Key) and,
    /// when the server answers 202, polls the job until it succeeds, fails or <see cref="GetOptions.Timeout"/> passes.
    /// </summary>
    /// <param name="video">A watch / youtu.be / Shorts link or an 11-character video id, passed to the server as is.</param>
    /// <exception cref="YouTubeTranscriptException">The server rejected the request, the job failed (code from <c>error.code</c>, else <c>TRANSCRIPT_FAILED</c>) or it took too long (<c>TIMEOUT</c>, with <c>JobId</c>).</exception>
    public async Task<TranscriptResult> GetAsync(string video, GetOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new GetOptions();
        var clock = Stopwatch.StartNew();

        var first = await PostAsync(video, options, 10000, cancellationToken).ConfigureAwait(false);
        if (first.IsSuccess) return first;
        if (first.Status == "failed") throw JobFailed(first);

        var jobId = first.JobId ?? throw new YouTubeTranscriptException(
            "INVALID_RESPONSE", "The server answered without a transcript or a jobId.");

        while (true)
        {
            var remaining = options.Timeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) throw JobTimeout(jobId, options.Timeout);

            await Task.Delay(Min(options.PollInterval, remaining), cancellationToken).ConfigureAwait(false);

            TranscriptResult job;
            try
            {
                job = await JobAsync(jobId, cancellationToken).ConfigureAwait(false);
            }
            catch (YouTubeTranscriptException ex) when (ex.Status == 429)
            {
                // Rate limited while polling is not a failure: wait as told, then keep polling.
                var wait = TimeSpan.FromSeconds(Math.Min(ex.RetryAfter ?? options.PollInterval.TotalSeconds, 60));
                var left = options.Timeout - clock.Elapsed;
                if (left > TimeSpan.Zero) await Task.Delay(Min(wait, left), cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (job.IsSuccess) return job;
            if (job.Status == "failed") throw JobFailed(job);
        }
    }

    /// <summary>
    /// Sends <c>POST /v1/transcript</c> once and returns the first answer as is: the finished result
    /// (<c>Status == "success"</c>) or a job (<c>pending</c> / <c>processing</c>, with <c>JobId</c>).
    /// </summary>
    public Task<TranscriptResult> SubmitAsync(string video, SubmitOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new SubmitOptions();
        return PostAsync(video, options, options.WaitMs, cancellationToken);
    }

    /// <summary>Reads a job: still running, failed, or the finished transcript once <c>Status</c> is <c>success</c>.</summary>
    public async Task<TranscriptResult> JobAsync(string jobId, CancellationToken cancellationToken = default)
    {
        var response = await _client.GetAsync("/v1/transcript/job/" + YouTubeTranscriptClient.Esc(jobId), null, cancellationToken).ConfigureAwait(false);
        return Json.Parse<TranscriptResult>(response.Body);
    }

    /// <summary>Video details and caption languages. Free.</summary>
    public async Task<VideoInfo> InfoAsync(string video, CancellationToken cancellationToken = default)
    {
        var response = await _client.GetAsync(
            "/v1/transcript/info", new[] { YouTubeTranscriptClient.Q("url", video) }, cancellationToken).ConfigureAwait(false);
        return Json.Parse<VideoInfo>(response.Body);
    }

    /// <summary>Lists the transcripts saved in your library.</summary>
    public async Task<TranscriptList> ListAsync(ListOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new ListOptions();
        var query = new[]
        {
            YouTubeTranscriptClient.Q("q", options.Q),
            YouTubeTranscriptClient.Q("lang", options.Lang),
            YouTubeTranscriptClient.Q("sort", options.Sort),
            YouTubeTranscriptClient.Q("page", options.Page?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            YouTubeTranscriptClient.Q("pageSize", options.PageSize?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        var response = await _client.GetAsync("/v1/library/transcripts", query, cancellationToken).ConfigureAwait(false);
        return Json.Parse<TranscriptList>(response.Body);
    }

    /// <summary>
    /// Downloads a saved transcript as text. <paramref name="format"/> is <c>txt</c> (default), <c>srt</c>,
    /// <c>vtt</c>, <c>json</c> or <c>md</c>; <c>json</c> is returned as a string too.
    /// </summary>
    public async Task<string> DownloadAsync(string videoId, string format = "txt", string? language = null, CancellationToken cancellationToken = default)
    {
        var query = new[] { YouTubeTranscriptClient.Q("format", format), YouTubeTranscriptClient.Q("language", language) };
        var response = await _client.GetAsync(
            $"/v1/library/transcripts/youtube/{YouTubeTranscriptClient.Esc(videoId)}/download", query, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetString(response.Body);
    }

    /// <summary>Removes a transcript from your library.</summary>
    public async Task<RemovedResult> DeleteAsync(string videoId, string? language = null, CancellationToken cancellationToken = default)
    {
        var response = await _client.SendAsync(
            HttpMethod.Delete,
            $"/v1/library/transcripts/youtube/{YouTubeTranscriptClient.Esc(videoId)}",
            new[] { YouTubeTranscriptClient.Q("language", language) },
            null, retry: true, idempotencyKey: null, cancellationToken).ConfigureAwait(false);
        return Json.Parse<RemovedResult>(response.Body);
    }

    private async Task<TranscriptResult> PostAsync(string video, TranscriptRequestOptions options, int? waitMs, CancellationToken ct)
    {
        var body = Json.Serialize(new Dictionary<string, object?>
        {
            ["url"] = video,
            ["waitMs"] = waitMs,
            ["language"] = options.Language,
            ["format"] = options.Format,
            ["includeTimestamp"] = options.IncludeTimestamp,
            ["sendMetadata"] = options.SendMetadata,
            ["confirmCredits"] = options.ConfirmCredits,
        });

        // One key per call: automatic retries send the very same key, so the server never starts (or charges) twice.
        var key = options.IdempotencyKey ?? Guid.NewGuid().ToString();
        var response = await _client.SendAsync(
            HttpMethod.Post, "/v1/transcript", null, body, retry: true, idempotencyKey: key, ct).ConfigureAwait(false);
        return Json.Parse<TranscriptResult>(response.Body);
    }

    private static YouTubeTranscriptException JobFailed(TranscriptResult job) =>
        new(string.IsNullOrEmpty(job.Error?.Code) ? "TRANSCRIPT_FAILED" : job.Error!.Code!,
            job.Error?.Message ?? "The transcript job failed.",
            jobId: job.JobId);

    private static YouTubeTranscriptException JobTimeout(string jobId, TimeSpan timeout) =>
        new("TIMEOUT", $"The transcript was not ready after {timeout.TotalSeconds:0.###} seconds (job {jobId}).", jobId: jobId);

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
