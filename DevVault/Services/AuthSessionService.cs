using DevVault.Data;
using Npgsql;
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
        Guid UserId, string Provider, string? UserAgent);

    // Cache is shared by all request scopes. Never hold this lock across I/O.
    private static readonly Lock ExchangeLock = new();

    private int RefreshDays =>
        Math.Clamp(config.GetValue("Auth:RefreshTokenDays", 14), 1, 90);

    public async Task<(User? User, string? Error)> FindOrLinkUserAsync(
        ExternalIdentity identity, CancellationToken ct)
    {
        var isGitHub = identity.Provider.Equals("GitHub", StringComparison.OrdinalIgnoreCase);
        var normalizedEmail = identity.Email?.Trim().ToLowerInvariant();

        if ((!isGitHub && !identity.Provider.Equals("Google", StringComparison.OrdinalIgnoreCase)) ||
            string.IsNullOrWhiteSpace(identity.ProviderUserId) || identity.ProviderUserId.Length > 128 ||
            normalizedEmail?.Length > 320)
            return (null, "login_failed");

        // Lock matching accounts before checking or filling a provider slot.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        User? user = isGitHub
            ? await db.Users.SingleOrDefaultAsync(u => u.GitHubId == identity.ProviderUserId, ct)
            : await db.Users.SingleOrDefaultAsync(u => u.GoogleId == identity.ProviderUserId, ct);

        // Only verified provider email may link two identities.
        if (user is null && identity.EmailVerified && !string.IsNullOrEmpty(normalizedEmail))
        {
            user = await db.Users.FromSql(
                $"""SELECT * FROM "Users" WHERE "EmailKey" = {normalizedEmail} FOR UPDATE""")
                .SingleOrDefaultAsync(ct);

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

        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return (user, null);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent first login won. Never overwrite its account mapping.
            return (null, "account_conflict");
        }
    }

    public Task<string> CreateOneTimeCodeAsync(
        User user, string provider, string? userAgent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var code = tokens.CreateOpaqueToken();
        cache.Set(CacheKey(code), new PendingExchange(user.Id, provider, Truncate(userAgent, 256)),
            TimeSpan.FromSeconds(60));
        return Task.FromResult(code);
    }

    public async Task<SessionIssueResult?> ExchangeCodeAsync(string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 128) return null;
        var key = CacheKey(code.Trim());
        PendingExchange? pending;
        lock (ExchangeLock)
        {
            if (!cache.TryGetValue(key, out pending) || pending is null) return null;
            cache.Remove(key);
        }

        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == pending.UserId, ct);
        if (user is null) return null;

        var rawRefresh = tokens.CreateOpaqueToken();
        var expiresAt = DateTime.UtcNow.AddDays(RefreshDays);
        var issuedSession = new UserSession
        {
            UserId = user.Id,
            TokenHash = tokens.HashToken(rawRefresh),
            Provider = pending.Provider,
            UserAgent = pending.UserAgent,
            ExpiresAt = expiresAt
        };
        db.UserSessions.Add(issuedSession);
        await db.SaveChangesAsync(ct);

        return BuildResult(user, issuedSession, rawRefresh);
    }

    public async Task<SessionIssueResult?> RefreshAsync(
        string rawRefreshToken, string? userAgent, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawRefreshToken)) return null;

        var hash = tokens.HashToken(rawRefreshToken);
        var session = await db.UserSessions.AsNoTracking()
            .Include(s => s.User)
            .SingleOrDefaultAsync(s => s.TokenHash == hash, ct);

        if (session?.User is null) return null;

        var now = DateTime.UtcNow;

        if (session.ExpiresAt <= now) return null;

        // Reuse detection: revoked token presented again -> revoke all user sessions
        if (session.RevokedAt.HasValue)
        {
            // A cookie left behind by explicit logout must not revoke a later sign-in.
            if (session.ReplacedByTokenHash is null) return null;
            logger.LogWarning("Refresh token reuse detected for user {UserId}; revoking all sessions",
                session.UserId);
            await RevokeAllSessionsAsync(session.UserId, ct);
            return null;
        }

        // Rotate refresh token
        var newRawRefresh = tokens.CreateOpaqueToken();
        var newHash = tokens.HashToken(newRawRefresh);

        // Claim and replace in one transaction. Competing requests cannot both win.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockSessionsAsync(session.UserId, ct);
        now = DateTime.UtcNow;
        var newExpiresAt = now.AddDays(RefreshDays);
        var claimed = await db.UserSessions
            .Where(s => s.Id == session.Id && s.RevokedAt == null && s.ExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(s => s.RevokedAt, now)
                .SetProperty(s => s.ReplacedByTokenHash, newHash), ct);
        if (claimed != 1) return null;

        var issuedSession = new UserSession
        {
            UserId = session.UserId,
            TokenHash = newHash,
            Provider = session.Provider,
            UserAgent = Truncate(userAgent ?? session.UserAgent, 256),
            CreatedAt = now,
            ExpiresAt = newExpiresAt
        };
        db.UserSessions.Add(issuedSession);

        await db.SaveChangesAsync(ct);

        await transaction.CommitAsync(ct);
        return BuildResult(session.User, issuedSession, newRawRefresh);
    }

    private SessionIssueResult BuildResult(User user, UserSession session, string refreshToken)
    {
        var (accessToken, expires) = tokens.CreateAccessToken(user, session.Id);
        var payload = new AuthTokenResponse(accessToken, expires, ToUserResponse(user));
        return new SessionIssueResult(payload, refreshToken, session.ExpiresAt);
    }

    public async Task RevokeSessionAsync(string rawRefreshToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawRefreshToken)) return;
        var hash = tokens.HashToken(rawRefreshToken);
        var owner = await db.UserSessions.Where(s => s.TokenHash == hash)
            .Select(s => (Guid?)s.UserId).SingleOrDefaultAsync(ct);
        if (owner is not Guid userId) return;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockSessionsAsync(userId, ct);
        // A refresh may have committed while logout was in flight. Follow only this
        // device's replacements, including when more than one rotation completed.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH RECURSIVE chain AS (
                SELECT "TokenHash", "ReplacedByTokenHash" FROM "UserSessions"
                WHERE "UserId" = {userId} AND "TokenHash" = {hash}
                UNION
                SELECT s."TokenHash", s."ReplacedByTokenHash" FROM "UserSessions" s
                JOIN chain c ON s."TokenHash" = c."ReplacedByTokenHash"
                WHERE s."UserId" = {userId}
            )
            UPDATE "UserSessions" SET "RevokedAt" = now()
            WHERE "UserId" = {userId} AND "RevokedAt" IS NULL
              AND "TokenHash" IN (SELECT "TokenHash" FROM chain)
            """, ct);
        await transaction.CommitAsync(ct);
    }

    public async Task RevokeAllSessionsAsync(Guid userId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockSessionsAsync(userId, ct);
        await db.UserSessions
            .Where(s => s.UserId == userId && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTime.UtcNow), ct);
        await transaction.CommitAsync(ct);
    }

    // Serialize rotation and global logout per account. The revoke query must see
    // a replacement row even if its transaction was still committing at logout.
    private Task LockSessionsAsync(Guid userId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({userId.ToString()}, 0))", ct);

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