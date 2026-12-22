using System.Security.Claims;
using System.Text.RegularExpressions;
using DevVault.Data;
using DevVault.DTOs;
using DevVault.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DevVault.Endpoints;

public static class ProjectEndpoints
{
    public static void MapProjectEndpoints(this IEndpointRouteBuilder routes)
    {
        var projects = routes.MapGroup("/api/projects")
            .WithTags("Projects")
            .RequireAuthorization();

        projects.MapGet("", ListAsync);
        projects.MapGet("/{id:guid}", GetAsync).WithName("GetProject");
        projects.MapPost("", CreateAsync);
        projects.MapPut("/{id:guid}", UpdateAsync);
        projects.MapDelete("/{id:guid}", DeleteAsync);
    }

    private static bool TryGetUserId(ClaimsPrincipal user, out Guid id) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out id);

    private static ProjectResponse Response(Project project) =>
        new(project.Id, project.Name, project.TechStack, project.Color, project.CreatedAt);

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        if (!TryGetUserId(user, out var owner)) return Results.Unauthorized();

        var projects = await db.Projects.AsNoTracking()
            .Where(p => p.UserId == owner)
            .OrderBy(p => p.Name)
            .Select(p => new ProjectResponse(p.Id, p.Name, p.TechStack, p.Color, p.CreatedAt))
            .ToListAsync(ct);
        return Results.Ok(projects);
    }

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        if (!TryGetUserId(user, out var owner)) return Results.Unauthorized();

        var project = await db.Projects.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == id && p.UserId == owner, ct);
        return project is null ? Results.NotFound() : Results.Ok(Response(project));
    }

    private static async Task<IResult> CreateAsync(
        ProjectRequest request, ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        if (!TryGetUserId(user, out var owner)) return Results.Unauthorized();

        var project = new Project { UserId = owner, Name = string.Empty };
        db.Projects.Add(project);
        return await SaveAsync(project, request, db, true, ct);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, ProjectRequest request, ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        if (!TryGetUserId(user, out var owner)) return Results.Unauthorized();

        var project = await db.Projects.SingleOrDefaultAsync(p => p.Id == id && p.UserId == owner, ct);
        if (project is null) return Results.NotFound();
        return await SaveAsync(project, request, db, false, ct);
    }

    private static async Task<IResult> SaveAsync(
        Project project, ProjectRequest request, AppDbContext db, bool creating, CancellationToken ct)
    {
        var name = request.Name?.Trim();
        var stack = request.TechStack?.Trim();
        var color = request.Color?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100 || name.Contains('\0'))
            return Results.Problem(statusCode: 400, title: "Enter a project name of 1 to 100 characters.");
        if (name.Equals("General", StringComparison.OrdinalIgnoreCase))
            return Results.Problem(statusCode: 400, title: "General is reserved for unassigned releases.");
        if (stack is { Length: > 250 } || stack?.Contains('\0') == true)
            return Results.Problem(statusCode: 400, title: "Tech stack must be valid text of at most 250 characters.");
        if (!string.IsNullOrEmpty(color) && !Regex.IsMatch(color, "^#[0-9a-fA-F]{6}$"))
            return Results.Problem(statusCode: 400, title: "Use a color like #FFA17B.");

        project.Name = name;
        project.TechStack = string.IsNullOrEmpty(stack) ? null : stack;
        project.Color = string.IsNullOrEmpty(color) ? null : color;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.NotFound();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Projects_UserId_NameKey" })
        {
            return Results.Problem(statusCode: 409, title: "You already have a project with that name.");
        }

        return creating
            ? Results.Created($"/api/projects/{project.Id}", Response(project))
            : Results.Ok(Response(project));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        if (!TryGetUserId(user, out var owner)) return Results.Unauthorized();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Lock the parent so no new foreign key can be attached during reassignment.
        var projects = await db.Projects.FromSql(
            $"""SELECT * FROM "Projects" WHERE "Id" = {id} AND "UserId" = {owner} FOR UPDATE""")
            .ToListAsync(ct);
        if (projects.Count == 0) return Results.NotFound();

        await db.SavedReleases.Where(r => r.UserId == owner && r.ProjectId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ProjectId, (Guid?)null), ct);
        db.Projects.Remove(projects.Single());
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }
}
