using System.Text.Json;

namespace YouTubeTranscriptNet;

internal static class Json
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Deserializes a response body; keeps the whole JSON in <see cref="ApiObject.Raw"/>.</summary>
    internal static T Parse<T>(byte[] body, string? requestId = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var value = doc.RootElement.Deserialize<T>(Options)
                ?? throw new JsonException("The response body is empty.");
            if (value is ApiObject obj) obj.Raw = doc.RootElement.Clone();
            return value;
        }
        catch (JsonException ex)
        {
            throw new YouTubeTranscriptException(
                "INVALID_RESPONSE", "The server answered with a body that is not the expected JSON: " + ex.Message,
                requestId: requestId, innerException: ex);
        }
    }

    internal static string Serialize(IDictionary<string, object?> body)
    {
        var clean = body.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value);
        return JsonSerializer.Serialize(clean, Options);
    }
}
