using System.Security.Claims;
using DevVault.Data;
using DevVault.DTOs;
using DevVault.Models;
using Microsoft.EntityFrameworkCore;

namespace DevVault.Endpoints;

public static class VaultEndpoints
{
    public static void MapVaultEndpoints(this IEndpointRouteBuilder routes)
    {
        var vault = routes.MapGroup("/api/vault")
            .WithTags("Vault")
            .RequireAuthorization();

        vault.MapPost("", SaveAsync);
        vault.MapGet("/history", HistoryAsync);
        vault.MapGet("/{id:guid}", DetailAsync).WithName("GetReleaseDetail");
    }

    private static bool TryGetUserId(ClaimsPrincipal principal, out Guid id) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out id);

    private static async Task<IResult> SaveAsync(
        SaveReleaseRequest request, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!TryGetUserId(principal, out var userId))
            return Results.Unauthorized();

        var release = new SavedRelease
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Title = request.Title ?? "Untitled Release",
            RawInput = request.RawInput ?? "",
            MarkdownNotes = request.MarkdownNotes ?? "",
            SocialPost = request.SocialPost ?? "",
            SemanticVersion = request.SemanticVersion ?? "Patch",
            CreatedAt = DateTime.UtcNow
        };

        db.SavedReleases.Add(release);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/vault/{release.Id}", release);
    }

    private static async Task<IResult> HistoryAsync(
        AppDbContext db, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!TryGetUserId(principal, out var userId))
            return Results.Unauthorized();

        var history = await db.SavedReleases.AsNoTracking()
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(ct);

        return Results.Ok(history);
    }

    private static async Task<IResult> DetailAsync(
        Guid id, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!TryGetUserId(principal, out var userId))
            return Results.Unauthorized();

        var release = await db.SavedReleases.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == id && r.UserId == userId, ct);

        return release is null ? Results.NotFound() : Results.Ok(release);
    }
}
