using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using DevVault.Data;
using DevVault.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace DevVault.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder routes)
    {
        var auth = routes.MapGroup("/api/auth").WithTags("Authentication");
        auth.MapGet("/login", Login);
        auth.MapGet("/callback", CallbackAsync);
    }

    private static IResult Login()
    {
        return Results.Challenge(
            new AuthenticationProperties { RedirectUri = "/api/auth/callback" },
            new[] { "GitHub" }
        );
    }

    private static async Task<IResult> CallbackAsync(
        HttpContext context, AppDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        var frontendUrl = configuration["Cors:FrontendUrl"]?.TrimEnd('/');

        var result = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);

        if (!result.Succeeded)
            return Results.Redirect($"{frontendUrl}/?error=login_failed");

        var githubId = result.Principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var username = result.Principal.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown";

        if (string.IsNullOrEmpty(githubId))
            return Results.Redirect($"{frontendUrl}/?error=missing_github_id");

        var user = await db.Users.SingleOrDefaultAsync(u => u.GitHubId == githubId, ct);

        if (user == null)
        {
            user = new User
            {
                Id = Guid.NewGuid(),
                Username = username,
                GitHubId = githubId,
                CreatedAt = DateTime.UtcNow
            };
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
        }
        else if (user.Username != username)
        {
            user.Username = username;
            await db.SaveChangesAsync(ct);
        }

        var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(configuration["Jwt:Key"]!));
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim("username", user.Username)
        };

        var token = new JwtSecurityToken(
            issuer: configuration["Jwt:Issuer"],
            audience: configuration["Jwt:Audience"],
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(15),
            signingCredentials: credentials);

        var jwtString = new JwtSecurityTokenHandler().WriteToken(token);

        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

        return Results.Redirect($"{frontendUrl}/dashboard?token={jwtString}");
    }
}
