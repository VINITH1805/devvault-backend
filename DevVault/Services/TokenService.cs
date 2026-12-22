using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using DevVault.Models;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Tokens;

namespace DevVault.Services;

public sealed class TokenService(IConfiguration config) : ITokenService
{
    public const string RefreshCookieName = "devvault_refresh";

    public (string AccessToken, DateTime ExpiresAt) CreateAccessToken(User user, Guid sessionId)
    {
        var keyBytes = Encoding.UTF8.GetBytes(config["Jwt:Key"]!);
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(keyBytes), SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new("session_id", sessionId.ToString()),
            new("username", user.Username)
        };

        if (!string.IsNullOrWhiteSpace(user.Email))
            claims.Add(new Claim(JwtRegisteredClaimNames.Email, user.Email));

        var expiresAt = DateTime.UtcNow.AddMinutes(15);
        var token = new JwtSecurityToken(
            issuer: config["Jwt:Issuer"],
            audience: config["Jwt:Audience"],
            claims: claims,
            expires: expiresAt,
            signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }

    public string CreateOpaqueToken() =>
        WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public string HashToken(string rawToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexStringLower(bytes);
    }

    public CookieOptions CreateRefreshCookieOptions(HttpContext context, DateTime expiresAt)
    {
        var sameSite = ParseSameSite();
        return new CookieOptions
        {
            HttpOnly = true,
            Secure = sameSite == SameSiteMode.None || context.Request.IsHttps,
            SameSite = sameSite,
            Path = "/api/auth",
            Expires = new DateTimeOffset(expiresAt, TimeSpan.Zero),
            IsEssential = true
        };
    }

    public CookieOptions CreateExpiredCookieOptions(HttpContext context)
    {
        var sameSite = ParseSameSite();
        return new CookieOptions
        {
            HttpOnly = true,
            Secure = sameSite == SameSiteMode.None || context.Request.IsHttps,
            SameSite = sameSite,
            Path = "/api/auth",
            Expires = DateTimeOffset.UnixEpoch,
            IsEssential = true
        };
    }

    private SameSiteMode ParseSameSite() =>
        config["Auth:CookieSameSite"]?.Trim().ToLowerInvariant() switch
        {
            "none" => SameSiteMode.None,
            "strict" => SameSiteMode.Strict,
            _ => SameSiteMode.Lax
        };
}