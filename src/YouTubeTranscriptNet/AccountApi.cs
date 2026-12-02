namespace YouTubeTranscriptNet;

/// <summary>Account information. Reach it as <c>client.Account</c>.</summary>
public sealed class AccountApi
{
    private readonly YouTubeTranscriptClient _client;

    internal AccountApi(YouTubeTranscriptClient client) => _client = client;

    /// <summary>Credits and limits: <c>Credits.Available</c>, <c>Credits.FreeToday</c>, <c>Batch.ItemsPerJob</c>, <c>Limits</c>.</summary>
    public async Task<Usage> UsageAsync(CancellationToken cancellationToken = default)
    {
        var response = await _client.GetAsync("/v1/usage", null, cancellationToken).ConfigureAwait(false);
        return Json.Parse<Usage>(response.Body);
    }
}
