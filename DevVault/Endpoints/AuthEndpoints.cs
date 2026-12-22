using System.Security.Claims;
using DevVault.Data;
using DevVault.DTOs;
using DevVault.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace DevVault.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder routes)
    {
        var auth = routes.MapGroup("/api/auth").WithTags("Authentication").RequireRateLimiting("auth");

        auth.MapGet("/providers", ProvidersAsync);
        auth.MapGet("/login", (IAuthenticationSchemeProvider schemes) => LoginAsync("github", schemes));
        auth.MapGet("/login/{provider}", LoginAsync);
        auth.MapGet("/callback/{provider}", CallbackAsync);
        auth.MapPost("/exchange", ExchangeAsync);
        auth.MapPost("/refresh", RefreshAsync);
        auth.MapPost("/logout", LogoutAsync);

        auth.MapGet("/session-status", SessionStatusAsync);
        auth.MapGet("/me", MeAsync).RequireAuthorization();
        auth.MapGet("/sessions", SessionsAsync).RequireAuthorization();
        auth.MapPost("/logout-all", LogoutAllAsync).RequireAuthorization();
    }

    private static async Task<IResult> ProvidersAsync(IAuthenticationSchemeProvider schemes)
    {
        var all = await schemes.GetAllSchemesAsync();
        var enabled = all
            .Select(s => s.Name)
            .Where(name => name is "GitHub" or "Google")
            .Select(name => name.ToLowerInvariant())
            .OrderBy(name => name)
            .ToArray();

        return Results.Ok(new { providers = enabled });
    }

    private static async Task<IResult> LoginAsync(
        string provider, IAuthenticationSchemeProvider schemes)
    {
        var scheme = ResolveScheme(provider);
        if (scheme is null || await schemes.GetSchemeAsync(scheme) is null)
            return Results.Problem(statusCode: 400, title: "Unsupported or unconfigured login provider.");

        return Results.Challenge(
            new AuthenticationProperties { Items = { ["provider"] = scheme }, RedirectUri = $"/api/auth/callback/{scheme.ToLowerInvariant()}" },
            new[] { scheme });
    }

    private static async Task<IResult> CallbackAsync(
        string provider,
        HttpContext context,
        IAuthSessionService authSessions,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var frontendUrl = configuration["Cors:FrontendUrl"]?.TrimEnd('/') ?? "";
        var scheme = ResolveScheme(provider);
        if (scheme is null)
            return Results.Redirect($"{frontendUrl}/login?error=unsupported_provider");

        var result = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

        if (!result.Succeeded || result.Principal is null || result.Properties is null || !result.Properties.Items.TryGetValue("provider", out var boundProvider) || boundProvider != scheme)
            return Results.Redirect($"{frontendUrl}/login?error=login_failed");

        var principal = result.Principal;
        var providerUserId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(providerUserId))
            return Results.Redirect($"{frontendUrl}/login?error=missing_provider_id");

        var email = scheme == "GitHub"
            ? principal.FindFirstValue("devvault:verified_email")
            : principal.FindFirstValue(ClaimTypes.Email);
        var emailVerified = !string.IsNullOrWhiteSpace(email) &&
            (scheme == "GitHub" || string.Equals(principal.FindFirstValue("email_verified"),
                "true", StringComparison.OrdinalIgnoreCase));

        var avatarUrl = principal.FindFirstValue("picture")
            ?? principal.FindFirstValue("avatar_url")
            ?? principal.FindFirstValue("urn:github:avatar");

        var username = scheme == "GitHub"
            ? principal.FindFirstValue(ClaimTypes.Name)
            : null;

        var displayName = scheme == "GitHub"
            ? principal.FindFirstValue("urn:github:name") ?? principal.FindFirstValue(ClaimTypes.Name)
            : principal.FindFirstValue(ClaimTypes.Name);

        var identity = new ExternalIdentity(
            scheme, providerUserId, email, emailVerified, username, displayName, avatarUrl);

        var (user, error) = await authSessions.FindOrLinkUserAsync(identity, ct);
        if (user is null)
            return Results.Redirect($"{frontendUrl}/login?error={error ?? "login_failed"}");

        var userAgent = context.Request.Headers.UserAgent.ToString();
        var code = await authSessions.CreateOneTimeCodeAsync(user, scheme, userAgent, ct);

        return Results.Redirect($"{frontendUrl}/auth/callback?code={Uri.EscapeDataString(code)}");
    }

    private static async Task<IResult> ExchangeAsync(
        ExchangeCodeRequest request,
        HttpContext context,
        IAuthSessionService authSessions,
        ITokenService tokens,
        CancellationToken ct)
    {
        var issued = await authSessions.ExchangeCodeAsync(request.Code, ct);
        if (issued is null)
            return Results.Unauthorized();

        context.Response.Cookies.Append(
            TokenService.RefreshCookieName,
            issued.RawRefreshToken,
            tokens.CreateRefreshCookieOptions(context, issued.RefreshExpiresAt));

        return Results.Ok(issued.Payload);
    }

    private static async Task<IResult> RefreshAsync(
        HttpContext context,
        IAuthSessionService authSessions,
        ITokenService tokens,
        CancellationToken ct)
    {
        if (!context.Request.Cookies.TryGetValue(TokenService.RefreshCookieName, out var rawRefresh))
            return Results.Unauthorized();

        var userAgent = context.Request.Headers.UserAgent.ToString();
        var issued = await authSessions.RefreshAsync(rawRefresh, userAgent, ct);
        if (issued is null)
        {
            context.Response.Cookies.Delete(
                TokenService.RefreshCookieName,
                tokens.CreateExpiredCookieOptions(context));
            return Results.Unauthorized();
        }

        context.Response.Cookies.Append(
            TokenService.RefreshCookieName,
            issued.RawRefreshToken,
            tokens.CreateRefreshCookieOptions(context, issued.RefreshExpiresAt));

        return Results.Ok(issued.Payload);
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext context,
        IAuthSessionService authSessions,
        ITokenService tokens,
        CancellationToken ct)
    {
        if (context.Request.Cookies.TryGetValue(TokenService.RefreshCookieName, out var rawRefresh))
            await authSessions.RevokeSessionAsync(rawRefresh, ct);

        context.Response.Cookies.Delete(
            TokenService.RefreshCookieName,
            tokens.CreateExpiredCookieOptions(context));

        return Results.NoContent();
    }

    private static async Task<IResult> LogoutAllAsync(
        HttpContext context,
        ClaimsPrincipal principal,
        IAuthSessionService authSessions,
        ITokenService tokens,
        CancellationToken ct)
    {
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Results.Unauthorized();

        await authSessions.RevokeAllSessionsAsync(userId, ct);
        context.Response.Cookies.Delete(
            TokenService.RefreshCookieName,
            tokens.CreateExpiredCookieOptions(context));

        return Results.NoContent();
    }

    private static async Task<IResult> MeAsync(
        ClaimsPrincipal principal,
        AppDbContext db,
        IAuthSessionService authSessions,
        CancellationToken ct)
    {
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Results.Unauthorized();

        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, ct);
        return user is null ? Results.NotFound() : Results.Ok(authSessions.ToUserResponse(user));
    }

    // A passive tab check must not rotate tokens or extend an idle session.
    private static async Task<IResult> SessionStatusAsync(
        HttpContext context, AppDbContext db, ITokenService tokens, CancellationToken ct)
    {
        if (!context.Request.Cookies.TryGetValue(TokenService.RefreshCookieName, out var cookie))
            return Results.Unauthorized();

        var hash = tokens.HashToken(cookie);
        var active = await db.UserSessions.AnyAsync(s =>
            s.TokenHash == hash && s.RevokedAt == null && s.ExpiresAt > DateTime.UtcNow, ct);
        return active ? Results.NoContent() : Results.Unauthorized();
    }

    private static async Task<IResult> SessionsAsync(
        HttpContext context,
        ClaimsPrincipal principal,
        AppDbContext db,
        ITokenService tokens,
        CancellationToken ct)
    {
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Results.Unauthorized();

        string? currentHash = context.Request.Cookies.TryGetValue(TokenService.RefreshCookieName, out var raw)
            ? tokens.HashToken(raw)
            : null;

        var now = DateTime.UtcNow;
        var sessions = await db.UserSessions.AsNoTracking()
            .Where(s => s.UserId == userId && s.RevokedAt == null && s.ExpiresAt > now)
            .OrderByDescending(s => s.CreatedAt)
            .Select(s => new ActiveSessionResponse(
                s.Id,
                s.Provider,
                s.UserAgent,
                s.CreatedAt,
                s.ExpiresAt,
                currentHash != null && s.TokenHash == currentHash))
            .ToListAsync(ct);

        return Results.Ok(sessions);
    }

    private static string? ResolveScheme(string provider) =>
        provider.Trim().ToLowerInvariant() switch
        {
            "github" => "GitHub",
            "google" => "Google",
            _ => null
        };
}