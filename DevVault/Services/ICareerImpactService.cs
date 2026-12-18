namespace DevVault.Services;

public interface ICareerImpactService
{
    Task<CareerDraft?> CreateAsync(
        IReadOnlyList<CareerRelease> releases,
        string role,
        string focus,
        CancellationToken ct);
}