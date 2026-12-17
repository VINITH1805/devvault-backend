namespace DevVault.Services;

public sealed class GenerateReleaseRequest
{
    public string RawGitDiff { get; set; } = string.Empty;
    public string? Audience { get; set; }
}

public sealed record AIReleaseResponse(
    string SemanticVersion,
    string MarkdownNotes,
    string ExecutiveSummary,
    string SocialPost)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public GenerationMetadata? GenerationMetadata { get; init; }
}

public sealed record GenerationMetadata(string ModelUsed, bool FallbackUsed, long DurationMs);
