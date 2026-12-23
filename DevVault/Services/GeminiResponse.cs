using System.Text.Json;

namespace DevVault.Services;

internal static class GeminiResponse
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static T? Read<T>(string json) where T : class
    {
        try
        {
            var candidate = JsonSerializer.Deserialize<Envelope>(json, Options)?.Candidates?.FirstOrDefault();
            if (candidate?.FinishReason != "STOP" || candidate.Content?.Parts is not { Length: > 0 } parts)
                return null;

            var text = string.Concat(parts.Where(p => p is { Thought: false }).Select(p => p.Text));
            return JsonSerializer.Deserialize<T>(text, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Envelope(Candidate[]? Candidates);
    private sealed record Candidate(string? FinishReason, Content? Content);
    private sealed record Content(Part[]? Parts);
    private sealed record Part(string? Text, bool Thought = false);
}
