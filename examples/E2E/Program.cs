// End-to-end check against a real API.
//   export YTT_API_KEY=ytt_...
//   dotnet run --project examples/E2E
// Prints "ok <step>" per step and exits non-zero at the first step that fails. The key is never printed.

using YouTubeTranscriptNet;

const string VideoUrl = "https://www.youtube.com/watch?v=jNQXAC9IVRw";

var failures = 0;
var client = new YouTubeTranscriptClient();

await Step("1 account.usage", async () =>
{
    var usage = await client.Account.UsageAsync();
    Expect(usage.Raw.GetProperty("credits").GetProperty("available").ValueKind == System.Text.Json.JsonValueKind.Number,
        "credits.available is not a number");
});

await Step("2 transcripts.info", async () =>
{
    var info = await client.Transcripts.InfoAsync(VideoUrl);
    Expect(!string.IsNullOrWhiteSpace(info.Title), "title is empty");
});

await Step("3 transcripts.get (json)", async () =>
{
    var result = await client.Transcripts.GetAsync("jNQXAC9IVRw");
    Expect(result.Status == "success", $"status is {result.Status}");
    var segments = result.Transcript?.Segments;
    Expect(segments is { Count: > 0 }, "transcript.segments is empty");
    Expect(segments![0].Start is not null, "first segment has no start");
});

await Step("4 transcripts.get (format=text)", async () =>
{
    var result = await client.Transcripts.GetAsync("https://youtu.be/jNQXAC9IVRw", new GetOptions { Format = "text" });
    Expect(!string.IsNullOrWhiteSpace(result.Text), "text is empty");
});

await Step("5 transcripts.download srt / vtt", async () =>
{
    var srt = await client.Transcripts.DownloadAsync("jNQXAC9IVRw", "srt");
    Expect(srt.Contains("-->"), "srt has no -->");
    var vtt = await client.Transcripts.DownloadAsync("jNQXAC9IVRw", "vtt");
    Expect(vtt.StartsWith("WEBVTT", StringComparison.Ordinal), "vtt does not start with WEBVTT");
});

await Step("6 transcripts.list", async () =>
{
    var list = await client.Transcripts.ListAsync(new ListOptions { PageSize = 5 });
    Expect(list.Total >= 1, $"total is {list.Total}");
    Expect(list.Transcripts.Count >= 1 && list.Transcripts.Count <= 5, $"transcripts has {list.Transcripts.Count} items");
});

await Step("7 batches create / wait / export / delete", async () =>
{
    var batch = await client.Batches.CreateAsync(new CreateBatchOptions
    {
        Items = new[] { VideoUrl, "https://youtu.be/9bZkp7q19f0" },
    });
    Expect(!string.IsNullOrEmpty(batch.Id), "batch id is empty");

    var done = await client.Batches.WaitAsync(batch.Id);
    Expect(done.Batch.Status == "completed", $"batch status is {done.Batch.Status}");

    var zip = await client.Batches.ExportAsync(batch.Id);
    Expect(zip.Length >= 2 && zip[0] == (byte)'P' && zip[1] == (byte)'K', "export does not start with PK");

    var removed = await client.Batches.DeleteAsync(batch.Id);
    Expect(removed.Removed, "batch was not removed");
});

await Step("8 errors", async () =>
{
    try
    {
        await client.Transcripts.GetAsync("https://www.youtube.com/watch?v=xxxxxxxxxxx");
        Expect(false, "get with a bad video did not throw");
    }
    catch (YouTubeTranscriptException ex)
    {
        Expect(ex.Code == "INVALID_VIDEO", $"code is {ex.Code}");
        Expect(ex.Status == 400, $"status is {ex.Status}");
        Expect(!string.IsNullOrEmpty(ex.RequestId), "requestId is empty");
    }

    var badKey = "ytt_" + new string('A', 43);
    using var wrong = new YouTubeTranscriptClient(new YouTubeTranscriptClientOptions { ApiKey = badKey });
    try
    {
        await wrong.Account.UsageAsync();
        Expect(false, "usage with a wrong key did not throw");
    }
    catch (YouTubeTranscriptException ex)
    {
        Expect(ex.Code == "INVALID_API_KEY", $"code is {ex.Code}");
        Expect(ex.Status == 401, $"status is {ex.Status}");
    }
});

await Step("9 missing key", () =>
{
    var saved = Environment.GetEnvironmentVariable("YTT_API_KEY");
    Environment.SetEnvironmentVariable("YTT_API_KEY", "");
    try
    {
        _ = new YouTubeTranscriptClient();
        Expect(false, "constructor did not throw");
    }
    catch (YouTubeTranscriptException ex)
    {
        Expect(ex.Code == "API_KEY_REQUIRED", $"code is {ex.Code}");
    }
    finally
    {
        Environment.SetEnvironmentVariable("YTT_API_KEY", saved);
    }

    return Task.CompletedTask;
});

client.Dispose();
return failures == 0 ? 0 : 1;

async Task Step(string name, Func<Task> body)
{
    if (failures > 0) return;
    try
    {
        await body();
        Console.WriteLine("ok " + name);
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
    }
}

static void Expect(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
