using DevVault.Models;

namespace DevVault.Services;

public interface ITokenService
{
    (string AccessToken, DateTime ExpiresAt) CreateAccessToken(User user, Guid sessionId);
    string CreateOpaqueToken();
    string HashToken(string rawToken);
    CookieOptions CreateRefreshCookieOptions(HttpContext context, DateTime expiresAt);
    CookieOptions CreateExpiredCookieOptions(HttpContext context);
}