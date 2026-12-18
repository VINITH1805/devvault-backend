namespace DevVault.DTOs;

public sealed record CareerImpactRequest(
    Guid? ProjectId = null,
    int Months = 6,
    string? Role = null,
    string? Focus = null,
    bool UnassignedOnly = false);