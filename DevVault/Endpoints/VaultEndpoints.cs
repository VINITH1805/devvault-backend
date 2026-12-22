using System.Security.Claims;
using DevVault.Data;
using DevVault.Services;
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
        vault.MapGet("/changelog", ChangelogAsync);
        vault.MapPatch("/{id:guid}", UpdateAsync);
        vault.MapDelete("/{id:guid}", DeleteAsync);
        vault.MapGet("/{id:guid}", DetailAsync).WithName("GetReleaseDetail");
    }

    private const string TagError = "Use up to 10 distinct, non-empty tags of 1 to 32 characters.";

    private static bool TryGetUserId(ClaimsPrincipal principal, out Guid id) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out id);

    private static async Task<IResult> SaveAsync(
        SaveReleaseRequest request, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!TryGetUserId(principal, out var userId))
            return Results.Unauthorized();

        var title = request.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > 200 || title.Any(char.IsControl))
            return Results.Problem(statusCode: 400, title: "Use a single-line title of 1 to 200 characters.");
        if (string.IsNullOrWhiteSpace(request.MarkdownNotes) || request.MarkdownNotes.Length > 100_000 ||
            request.RawInput?.Length > 250_000 || request.ExecutiveSummary?.Length > 20_000 ||
            request.SocialPost?.Length > 20_000 || request.SemanticVersion?.Length > 64 ||
            new[] {request.RawInput, request.MarkdownNotes, request.ExecutiveSummary,
                request.SocialPost, request.SemanticVersion}.Any(value => value?.Contains('\0') == true))
            return Results.Problem(statusCode: 400, title: "Missing notes, invalid text or release too large.");

        var tags = request.Tags;
        if (tags is null)
            tags = ReleaseTags.Suggest(request.Title, request.MarkdownNotes);
        else if (!ReleaseTags.TryNormalize(tags, out tags))
            return Results.Problem(statusCode: 400, title: TagError);

        var release = new SavedRelease
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = request.ProjectId,
            Tags = tags,
            Title = title,
            RawInput = request.RawInput ?? "",
            MarkdownNotes = request.MarkdownNotes ?? "",
            ExecutiveSummary = request.ExecutiveSummary?.Trim(),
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
            return Results.Problem(statusCode: 404, title: "Project not found.");
        }
        return Results.Created($"/api/vault/{release.Id}", release);
    }

    private static string Literal(string value) =>
        value.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");

    private static IQueryable<SavedRelease> Filtered(AppDbContext db, Guid owner, VaultFilters filters)
    {
        var query = db.SavedReleases.AsNoTracking().Where(r => r.UserId == owner);
        if (filters.General == true)
            query = query.Where(r => r.ProjectId == null);
        else if (filters.ProjectId.HasValue)
            query = query.Where(r => r.ProjectId == filters.ProjectId);

        if (!string.IsNullOrWhiteSpace(filters.Search))
        {
            var pattern = "%" + Literal(filters.Search.Trim()) + "%";
            query = query.Where(r => EF.Functions.ILike(r.Title, pattern, "!") ||
                EF.Functions.ILike(r.MarkdownNotes, pattern, "!") ||
                r.Tags.Any(t => EF.Functions.ILike(t, pattern, "!")));
        }

        if (!string.IsNullOrWhiteSpace(filters.Tag))
        {
            var tag = Literal(ReleaseTags.Clean(filters.Tag));
            query = query.Where(r => r.Tags.Any(t => EF.Functions.ILike(t, tag, "!")));
        }

        return query.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id);
    }

    private static string? Validate(VaultFilters filters)
    {
        if (filters.General == true && filters.ProjectId.HasValue)
            return "Choose either general or projectId.";
        if (filters.Search is { Length: > 200 } || filters.Search?.Contains('\0') == true)
            return "Search must be valid text up to 200 characters.";
        if (!string.IsNullOrWhiteSpace(filters.Tag) &&
            !ReleaseTags.TryNormalize([filters.Tag], out _))
            return TagError;
        return null;
    }

    private static async Task<IResult> HistoryAsync(
        [AsParameters] VaultFilters filters, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!TryGetUserId(principal, out var userId)) return Results.Unauthorized();
        if (Validate(filters) is string error) return Results.Problem(statusCode: 400, title: error);

        if (filters.Limit is < 1 or > 100 || filters.Offset is < 0 ||
            (filters.Offset.HasValue && !filters.Limit.HasValue))
            return Results.Problem(statusCode: 400, title: "Use limit 1–100 and a nonnegative offset.");

        var query = Filtered(db, userId, filters);
        if (filters.Limit is int limit)
            query = query.Skip(filters.Offset ?? 0).Take(limit);

        // Stream legacy unpaged requests without buffering the entire archive.
        return Results.Ok(query.AsAsyncEnumerable());
    }

    private static async Task<IResult> ChangelogAsync(
        [AsParameters] VaultFilters filters, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!TryGetUserId(principal, out var userId)) return Results.Unauthorized();
        if (Validate(filters) is string error) return Results.Problem(statusCode: 400, title: error);

        var query = Filtered(db, userId, filters)
            .Select(r => new { r.Title, r.CreatedAt, r.MarkdownNotes });

        return Results.Stream(async stream =>
        {
            await using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), leaveOpen: true);
            await writer.WriteLineAsync("# Changelog");
            await foreach (var release in query.AsAsyncEnumerable().WithCancellation(ct))
            {
                var title = release.Title.ReplaceLineEndings(" ");
                await writer.WriteLineAsync($"\n## {title} ({release.CreatedAt:yyyy-MM-dd})\n");
                await writer.WriteLineAsync(release.MarkdownNotes);
            }
        }, contentType: "text/markdown; charset=utf-8", fileDownloadName: "CHANGELOG.md");
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, UpdateReleaseRequest request, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!TryGetUserId(principal, out var userId)) return Results.Unauthorized();
        if (request.Title is null && request.Tags is null)
            return Results.Problem(statusCode: 400, title: "Supply a title or tags.");

        var title = request.Title?.Trim();
        if (title is not null && (title.Length is 0 or > 200 || title.Any(char.IsControl)))
            return Results.Problem(statusCode: 400, title: "Use a single-line title of 1 to 200 characters.");

        var tags = request.Tags;
        if (tags is not null && !ReleaseTags.TryNormalize(tags, out tags))
            return Results.Problem(statusCode: 400, title: TagError);

        var release = await db.SavedReleases.SingleOrDefaultAsync(
            r => r.Id == id && r.UserId == userId, ct);
        if (release is null) return Results.NotFound();

        if (title is not null) release.Title = title;
        if (tags is not null) release.Tags = tags;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.NotFound();
        }
        return Results.Ok(release);
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, AppDbContext db, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!TryGetUserId(principal, out var userId)) return Results.Unauthorized();
        var deleted = await db.SavedReleases.Where(r => r.Id == id && r.UserId == userId)
            .ExecuteDeleteAsync(ct);
        return deleted == 0 ? Results.NotFound() : Results.NoContent();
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
