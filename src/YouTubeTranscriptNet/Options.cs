namespace YouTubeTranscriptNet;

/// <summary>Client construction options. Everything is optional.</summary>
public sealed class YouTubeTranscriptClientOptions
{
    /// <summary>API key (<c>ytt_...</c>). Defaults to the <c>YTT_API_KEY</c> environment variable.</summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// API base URL. Defaults to the <c>YTT_BASE_URL</c> environment variable, then
    /// <c>https://api.youtubetranscript.net</c>. A trailing <c>/</c> is removed.
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>Timeout of a single HTTP request. Default 60 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Automatic retries for retryable failures (see README). Default 2.</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>Test hook: replaces the wait between retries.</summary>
    internal Func<TimeSpan, CancellationToken, Task>? Sleep { get; set; }
}

/// <summary>Options shared by <see cref="TranscriptsApi.GetAsync"/> and <see cref="TranscriptsApi.SubmitAsync"/>.</summary>
public class TranscriptRequestOptions
{
    /// <summary>
    /// Comma-separated priority list: BCP-47 caption language (<c>en</c>, <c>pt-BR</c>), <c>auto</c>,
    /// <c>asr</c> or <c>asr-&lt;code&gt;</c>. Server default <c>auto</c>.
    /// </summary>
    public string? Language { get; set; }

    /// <summary><c>json</c> (default) or <c>text</c>.</summary>
    public string? Format { get; set; }

    public bool? IncludeTimestamp { get; set; }
    public bool? SendMetadata { get; set; }

    /// <summary>Accept the cost of a video that needs more than 10 credits.</summary>
    public bool? ConfirmCredits { get; set; }

    /// <summary>
    /// Idempotency-Key to send. Defaults to a fresh UUID v4 per call; retries of one call always reuse it.
    /// </summary>
    public string? IdempotencyKey { get; set; }
}

public sealed class GetOptions : TranscriptRequestOptions
{
    /// <summary>How long to wait for a job in total. Default 300 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(300);

    /// <summary>Time between job polls. Default 2 seconds.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);
}

public sealed class SubmitOptions : TranscriptRequestOptions
{
    /// <summary>How long the server may hold the request for a fast result (0–10000 ms).</summary>
    public int? WaitMs { get; set; }
}

public sealed class ListOptions
{
    public string? Q { get; set; }
    public string? Lang { get; set; }

    /// <summary><c>recent</c> (default), <c>oldest</c> or <c>title</c>.</summary>
    public string? Sort { get; set; }

    public int? Page { get; set; }
    public int? PageSize { get; set; }
}

public sealed class CreateBatchOptions
{
    /// <summary>Video links. Give exactly one of <c>Items</c>, <c>Playlist</c>, <c>Channel</c>.</summary>
    public IReadOnlyList<string>? Items { get; set; }

    /// <summary>Playlist link or id.</summary>
    public string? Playlist { get; set; }

    /// <summary>Channel link, @handle or id.</summary>
    public string? Channel { get; set; }

    public string? Language { get; set; }

    /// <summary>Playlist / channel: at most this many videos.</summary>
    public int? Limit { get; set; }

    public string? Name { get; set; }
}

public sealed class WaitOptions
{
    /// <summary>How long to wait in total. Default 1800 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(1800);

    /// <summary>Time between polls. Default 3 seconds.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(3);
}

public sealed class ExportOptions
{
    /// <summary><c>zip</c> (default), <c>csv</c>, <c>txt</c>, <c>json</c>, <c>srt</c> or <c>vtt</c>.</summary>
    public string? Format { get; set; }

    /// <summary>Files inside a zip: <c>txt</c>, <c>srt</c>, <c>vtt</c>, <c>json</c> or <c>csv</c>.</summary>
    public string? Files { get; set; }

    public bool? Timestamps { get; set; }
}
