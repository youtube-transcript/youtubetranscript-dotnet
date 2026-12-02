using System.Text.Json;

namespace YouTubeTranscriptNet;

/// <summary>
/// The single error type thrown by the SDK, for server errors and local errors alike.
/// </summary>
public class YouTubeTranscriptException : Exception
{
    public YouTubeTranscriptException(
        string code,
        string message,
        int status = 0,
        string? requestId = null,
        double? retryAfter = null,
        JsonElement? details = null,
        string? jobId = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        Status = status;
        RequestId = requestId;
        RetryAfter = retryAfter;
        Details = details;
        JobId = jobId;
    }

    /// <summary>HTTP status. 0 for local errors (no response was received).</summary>
    public int Status { get; }

    /// <summary>
    /// Server <c>error.code</c>. Non-JSON responses use <c>HTTP_&lt;status&gt;</c>; local codes are
    /// <c>NETWORK_ERROR</c>, <c>TIMEOUT</c>, <c>API_KEY_REQUIRED</c>, <c>INVALID_REQUEST</c>,
    /// <c>TRANSCRIPT_FAILED</c> and <c>INVALID_RESPONSE</c>.
    /// </summary>
    public string Code { get; }

    /// <summary>Value of the <c>X-Request-Id</c> response header, if any.</summary>
    public string? RequestId { get; }

    /// <summary>Seconds from the <c>Retry-After</c> response header, if any.</summary>
    public double? RetryAfter { get; }

    /// <summary>The server's <c>error</c> object as is (for example <c>availableLanguages</c>, <c>creditsRequired</c>).</summary>
    public JsonElement? Details { get; }

    /// <summary>The transcript job the error belongs to, when known (for example on <c>TIMEOUT</c> while polling).</summary>
    public string? JobId { get; }

    /// <summary>True for 429, 5xx and <c>NETWORK_ERROR</c>.</summary>
    public bool Retryable => Status == 429 || Status >= 500 || Code == "NETWORK_ERROR";

    public override string ToString() =>
        $"{nameof(YouTubeTranscriptException)}: [{Code}] {Message} (status {Status}{(RequestId is null ? "" : ", request " + RequestId)})";
}
