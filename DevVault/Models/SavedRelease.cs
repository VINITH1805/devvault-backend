namespace DevVault.Models;

public sealed class SavedRelease
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }

    public Guid? ProjectId { get; set; }
    public string? ExecutiveSummary { get; set; }
    public string[] Tags { get; set; } = [];

    public string Title { get; set; } = string.Empty;
    public string RawInput { get; set; } = string.Empty;
    public string MarkdownNotes { get; set; } = string.Empty;
    public string SocialPost { get; set; } = string.Empty;

    public string SemanticVersion { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public User? User { get; set; }
}
