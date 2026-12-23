namespace DevVault.DTOs;

public sealed class SaveReleaseRequest
{
    public Guid? ProjectId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string RawInput { get; set; } = string.Empty;
    public string MarkdownNotes { get; set; } = string.Empty;
    public string? ExecutiveSummary { get; set; }
    public string SocialPost { get; set; } = string.Empty;
    public string SemanticVersion { get; set; } = string.Empty;
    public string[]? Tags { get; set; }
}

public sealed record UpdateReleaseRequest(string? Title, string[]? Tags);

public sealed class VaultFilters
{
    public Guid? ProjectId { get; init; }
    public int? Limit { get; init; }
    public int? Offset { get; init; }
    public bool? General { get; init; }
    public string? Search { get; init; }
    public string? Tag { get; init; }
}
