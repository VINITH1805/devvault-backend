namespace DevVault.Models;

public class User
{
    public Guid Id { get; set; }
    public string? GitHubId { get; set; }
    public string? GoogleId { get; set; }
    public string? Email { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string AvatarUrl { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<SavedRelease> SavedReleases { get; set; } = new List<SavedRelease>();
    public ICollection<UserSession> Sessions { get; set; } = new List<UserSession>();
}