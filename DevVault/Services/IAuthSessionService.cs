using DevVault.DTOs;
using DevVault.Models;

namespace DevVault.Services;

public sealed record ExternalIdentity(
    string Provider,
    string ProviderUserId,
    string? Email,
    bool EmailVerified,
    string? Username,
    string? Name,
    string? AvatarUrl
);

public sealed record SessionIssueResult(
    AuthTokenResponse Payload,
    string RawRefreshToken,
    DateTime RefreshExpiresAt
);

public interface IAuthSessionService
{
    Task<(User? User, string? Error)> FindOrLinkUserAsync(ExternalIdentity identity, CancellationToken ct);
    Task<string> CreateOneTimeCodeAsync(User user, string provider, string? userAgent, CancellationToken ct);
    Task<SessionIssueResult?> ExchangeCodeAsync(string code, CancellationToken ct);
    Task<SessionIssueResult?> RefreshAsync(string rawRefreshToken, string? userAgent, CancellationToken ct);
    Task RevokeSessionAsync(string rawRefreshToken, CancellationToken ct);
    Task RevokeAllSessionsAsync(Guid userId, CancellationToken ct);
    AuthUserResponse ToUserResponse(User user);
}