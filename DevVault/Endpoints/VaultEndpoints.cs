using System.Security.Claims;
using DevVault.Data;
using DevVault.DTOs;
using DevVault.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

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
            ProjectId = request.ProjectId,
            Title = request.Title ?? "Untitled Release",
            RawInput = request.RawInput ?? "",
            MarkdownNotes = request.MarkdownNotes ?? "",
            SocialPost = request.SocialPost ?? "",
            SemanticVersion = request.SemanticVersion ?? "Patch",
            CreatedAt = DateTime.UtcNow
        };

        db.SavedReleases.Add(release);
        // The composite foreign key verifies project ownership even during concurrent deletes.
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.ForeignKeyViolation,
            ConstraintName: "FK_SavedReleases_Projects_UserId_ProjectId"
        })
        {
            return Results.NotFound("Project not found.");
        }
        return Results.Created($"/api/vault/{release.Id}", release);
    }

    private static async Task<IResult> HistoryAsync(
        Guid? projectId, bool? general, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!TryGetUserId(principal, out var userId))
            return Results.Unauthorized();

        if (general == true && projectId.HasValue)
            return Results.BadRequest("Choose either general or projectId.");

        var query = db.SavedReleases.AsNoTracking().Where(r => r.UserId == userId);
        if (general == true)
            query = query.Where(r => r.ProjectId == null);
        else if (projectId.HasValue)
            query = query.Where(r => r.ProjectId == projectId);

        var history = await query.OrderByDescending(r => r.CreatedAt)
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
