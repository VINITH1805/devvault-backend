using System.Net;
using System.Security.Claims;
using DevVault.Data;
using DevVault.DTOs;
using DevVault.Services;
using Microsoft.EntityFrameworkCore;

namespace DevVault.Endpoints;

public static class CareerEndpoints
{
    public static void MapCareerEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/career/impact", GenerateAsync)
            .RequireAuthorization().RequireRateLimiting("ai")
            .WithTags("Career");
    }

    private static async Task<IResult> GenerateAsync(
        CareerImpactRequest request,
        AppDbContext db,
        ClaimsPrincipal principal,
        ICareerImpactService career,
        CancellationToken ct)
    {
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Results.Unauthorized();

        if (request.UnassignedOnly && request.ProjectId.HasValue)
            return Results.Problem(statusCode: 400, title: "Choose one project scope.");
        if (request.Months is < 1 or > 24)
            return Results.Problem(statusCode: 400, title: "Months must be between 1 and 24.");

        if (request.Role?.Length > 120 || request.Focus?.Length > 500)
            return Results.Problem(statusCode: 400, title: "Role or focus is too long.");

        if (request.ProjectId.HasValue && !await db.Projects.AsNoTracking()
                .AnyAsync(p => p.Id == request.ProjectId && p.UserId == userId, ct))
            return Results.Problem(statusCode: 404, title: "Project not found.");

        var since = DateTime.UtcNow.AddMonths(-request.Months);
        var query = db.SavedReleases.AsNoTracking()
            .Where(r => r.UserId == userId && r.CreatedAt >= since);

        if (request.ProjectId.HasValue)
            query = query.Where(r => r.ProjectId == request.ProjectId);
        else if (request.UnassignedOnly)
            query = query.Where(r => r.ProjectId == null);

        // Keep model input bounded (max 50 records), then restore chronological order.
        var recent = await query
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Take(50)
            .Select(r => new CareerRelease(
                r.Title.Length > 200 ? r.Title.Substring(0, 200) : r.Title,
                r.SemanticVersion,
                r.MarkdownNotes.Length > 4000 ? r.MarkdownNotes.Substring(0, 4000) : r.MarkdownNotes,
                r.ExecutiveSummary == null
                    ? ""
                    : r.ExecutiveSummary.Length > 1000
                        ? r.ExecutiveSummary.Substring(0, 1000)
                        : r.ExecutiveSummary,
                r.Tags,
                r.CreatedAt))
            .ToListAsync(ct);

        var records = recent.OrderBy(r => r.CreatedAt).ToList();
        if (records.Count == 0)
            return Results.Problem(statusCode: 409, title: "No saved releases in this scope and period.");

        try
        {
            var draft = await career.CreateAsync(
                records,
                request.Role?.Trim() ?? "",
                request.Focus?.Trim() ?? "",
                ct);

            return draft is null
                ? Results.Problem("Gemini returned an incomplete career draft.", statusCode: 502)
                : Results.Ok(new
                {
                    projectId = request.ProjectId,
                    unassignedOnly = request.UnassignedOnly,
                    months = request.Months,
                    source = new CareerSource(
                        records.Count,
                        records.Min(r => (DateTime?)r.CreatedAt),
                        records.Max(r => (DateTime?)r.CreatedAt)),
                    draft
                });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Results.Problem("Gemini timed out while preparing the career draft.", statusCode: 504);
        }
        catch (HttpRequestException ex)
        {
            return ex.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => Results.Problem("Gemini quota or rate limit reached.", statusCode: 429),
                HttpStatusCode.ServiceUnavailable => Results.Problem("Gemini is temporarily unavailable.", statusCode: 503),
                _ => Results.Problem("Gemini request failed. Check API configuration and connectivity.", statusCode: 502)
            };
        }
    }
}