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
    string SocialPost);
