namespace DevVault.DTOs;

public sealed record ProjectRequest(
    string? Name,
    string? TechStack = null,
    string? Color = null
);

public sealed record ProjectResponse(
    Guid Id,
    string Name,
    string? TechStack,
    string? Color,
    DateTime CreatedAt
);