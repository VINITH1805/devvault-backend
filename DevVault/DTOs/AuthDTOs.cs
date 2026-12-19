namespace DevVault.DTOs;

public sealed record ExchangeCodeRequest(string Code);

public sealed record AuthUserResponse(
    Guid Id,
    string Username,
    string Name,
    string? Email,
    string AvatarUrl,
    string[] LinkedProviders
);

public sealed record AuthTokenResponse(
    string AccessToken,
    DateTime ExpiresAt,
    AuthUserResponse User
);

public sealed record ActiveSessionResponse(
    Guid Id,
    string Provider,
    string? UserAgent,
    DateTime CreatedAt,
    DateTime ExpiresAt,
    bool IsCurrent
);