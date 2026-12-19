using DevVault.Data;
using DevVault.DTOs;
using DevVault.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace DevVault.Services;

public sealed class AuthSessionService(
    AppDbContext db,
    ITokenService tokens,
    IMemoryCache cache,
    IConfiguration config,
    ILogger<AuthSessionService> logger) : IAuthSessionService
{
    private sealed record PendingExchange(
        Guid UserId, string RawRefreshToken, DateTime RefreshExpiresAt);

    private int RefreshDays =>
        Math.Clamp(config.GetValue("Auth:RefreshTokenDays", 14), 1, 90);

    public async Task<(User? User, string? Error)> FindOrLinkUserAsync(
        ExternalIdentity identity, CancellationToken ct)
    {
        var isGitHub = identity.Provider.Equals("GitHub", StringComparison.OrdinalIgnoreCase);
        var normalizedEmail = identity.Email?.Trim().ToLowerInvariant();

        // 1. Direct lookup by provider ID
        User? user = isGitHub
            ? await db.Users.SingleOrDefaultAsync(u => u.GitHubId == identity.ProviderUserId, ct)
            : await db.Users.SingleOrDefaultAsync(u => u.GoogleId == identity.ProviderUserId, ct);

        // 2. Safe account linking by verified email
        if (user is null && identity.EmailVerified && !string.IsNullOrEmpty(normalizedEmail))
        {
            user = await db.Users.SingleOrDefaultAsync(
                u => EF.Property<string?>(u, "EmailKey") == normalizedEmail, ct);

            if (user is not null)
            {
                var existingProviderId = isGitHub ? user.GitHubId : user.GoogleId;
                if (!string.IsNullOrEmpty(existingProviderId) &&
                    existingProviderId != identity.ProviderUserId)
                {
                    logger.LogWarning("Blocked provider link conflict for {Provider} on user {UserId}",
                        identity.Provider, user.Id);
                    return (null, "account_conflict");
                }

                if (isGitHub) user.GitHubId = identity.ProviderUserId;
                else user.GoogleId = identity.ProviderUserId;
            }
        }

        // 3. Create new user if still not found
        if (user is null)
        {
            var fallbackUsername = DeriveUsername(identity);
            user = new User
            {
                Id = Guid.NewGuid(),
                GitHubId = isGitHub ? identity.ProviderUserId : null,
                GoogleId = isGitHub ? null : identity.ProviderUserId,
                Email = identity.EmailVerified ? normalizedEmail : null,
                Username = fallbackUsername,
                Name = identity.Name?.Trim() ?? fallbackUsername,
                AvatarUrl = identity.AvatarUrl?.Trim() ?? string.Empty,
                CreatedAt = DateTime.UtcNow
            };
            db.Users.Add(user);
        }
        else
        {
            // Keep profile fields fresh without clobbering existing values with blanks
            if (string.IsNullOrWhiteSpace(user.Email) && identity.EmailVerified && !string.IsNullOrEmpty(normalizedEmail))
                user.Email = normalizedEmail;
            if (!string.IsNullOrWhiteSpace(identity.Name))
                user.Name = identity.Name.Trim();
            if (!string.IsNullOrWhiteSpace(identity.AvatarUrl))
                user.AvatarUrl = identity.AvatarUrl.Trim();
            if (isGitHub && !string.IsNullOrWhiteSpace(identity.Username))
                user.Username = identity.Username.Trim();
        }

        await db.SaveChangesAsync(ct);
        return (user, null);
    }

    public async Task<string> CreateOneTimeCodeAsync(
        User user, string provider, string? userAgent, CancellationToken ct)
    {
        var rawRefresh = tokens.CreateOpaqueToken();
        var expiresAt = DateTime.UtcNow.AddDays(RefreshDays);

        db.UserSessions.Add(new UserSession
        {
            UserId = user.Id,
            TokenHash = tokens.HashToken(rawRefresh),
            Provider = provider,
            UserAgent = Truncate(userAgent, 256),
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = expiresAt
        });
        await db.SaveChangesAsync(ct);

        var oneTimeCode = tokens.CreateOpaqueToken();
        cache.Set(CacheKey(oneTimeCode),
            new PendingExchange(user.Id, rawRefresh, expiresAt),
            TimeSpan.FromSeconds(60));

        return oneTimeCode;
    }

    public async Task<SessionIssueResult?> ExchangeCodeAsync(string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var key = CacheKey(code.Trim());

        if (!cache.TryGetValue<PendingExchange>(key, out var pending) || pending is null)
            return null;

        // Enforce single-use
        cache.Remove(key);

        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == pending.UserId, ct);
        if (user is null) return null;

        var (accessToken, accessExpiresAt) = tokens.CreateAccessToken(user);
        var payload = new AuthTokenResponse(accessToken, accessExpiresAt, ToUserResponse(user));
        return new SessionIssueResult(payload, pending.RawRefreshToken, pending.RefreshExpiresAt);
    }

    public async Task<SessionIssueResult?> RefreshAsync(
        string rawRefreshToken, string? userAgent, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawRefreshToken)) return null;

        var hash = tokens.HashToken(rawRefreshToken);
        var session = await db.UserSessions
            .Include(s => s.User)
            .SingleOrDefaultAsync(s => s.TokenHash == hash, ct);

        if (session?.User is null) return null;

        var now = DateTime.UtcNow;

        // Reuse detection: revoked token presented again -> revoke all user sessions
        if (session.RevokedAt.HasValue)
        {
            logger.LogWarning("Refresh token reuse detected for user {UserId}; revoking all sessions",
                session.UserId);
            await RevokeAllSessionsAsync(session.UserId, ct);
            return null;
        }

        if (session.ExpiresAt <= now)
        {
            session.RevokedAt = now;
            await db.SaveChangesAsync(ct);
            return null;
        }

        // Rotate refresh token
        var newRawRefresh = tokens.CreateOpaqueToken();
        var newHash = tokens.HashToken(newRawRefresh);
        var newExpiresAt = now.AddDays(RefreshDays);

        session.RevokedAt = now;
        session.ReplacedByTokenHash = newHash;

        db.UserSessions.Add(new UserSession
        {
            UserId = session.UserId,
            TokenHash = newHash,
            Provider = session.Provider,
            UserAgent = Truncate(userAgent ?? session.UserAgent, 256),
            CreatedAt = now,
            ExpiresAt = newExpiresAt
        });

        await db.SaveChangesAsync(ct);

        var (accessToken, accessExpiresAt) = tokens.CreateAccessToken(session.User);
        var payload = new AuthTokenResponse(accessToken, accessExpiresAt, ToUserResponse(session.User));
        return new SessionIssueResult(payload, newRawRefresh, newExpiresAt);
    }

    public async Task RevokeSessionAsync(string rawRefreshToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawRefreshToken)) return;
        var hash = tokens.HashToken(rawRefreshToken);
        await db.UserSessions
            .Where(s => s.TokenHash == hash && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTime.UtcNow), ct);
    }

    public async Task RevokeAllSessionsAsync(Guid userId, CancellationToken ct)
    {
        await db.UserSessions
            .Where(s => s.UserId == userId && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTime.UtcNow), ct);
    }

    public AuthUserResponse ToUserResponse(User user)
    {
        var providers = new List<string>(2);
        if (!string.IsNullOrEmpty(user.GitHubId)) providers.Add("github");
        if (!string.IsNullOrEmpty(user.GoogleId)) providers.Add("google");

        return new AuthUserResponse(
            user.Id,
            user.Username,
            user.Name,
            user.Email,
            user.AvatarUrl,
            providers.ToArray());
    }

    private static string CacheKey(string code) => $"auth:code:{code}";

    private static string DeriveUsername(ExternalIdentity identity)
    {
        if (!string.IsNullOrWhiteSpace(identity.Username))
            return Truncate(identity.Username.Trim(), 50)!;
        if (!string.IsNullOrWhiteSpace(identity.Email) && identity.Email.Contains('@'))
            return Truncate(identity.Email.Split('@')[0].Trim(), 50)!;
        if (!string.IsNullOrWhiteSpace(identity.Name))
            return Truncate(identity.Name.Trim().Replace(" ", ""), 50)!;
        return "devvault-user";
    }

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= max ? value : value[..max];
}