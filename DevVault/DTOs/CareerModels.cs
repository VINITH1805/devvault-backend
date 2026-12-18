namespace DevVault.Services;

public sealed record CareerRelease(
    string Title,
    string Version,
    string Notes,
    string Summary,
    string[] Tags,
    DateTime CreatedAt);

public sealed record CareerDraft(
    string AppraisalSummary,
    string[] ResumeBullets,
    CareerStory[] StarStories);

public sealed record CareerStory(
    string Situation,
    string Task,
    string Action,
    string Result);

public sealed record CareerSource(
    int ReleaseCount,
    DateTime? From,
    DateTime? To);