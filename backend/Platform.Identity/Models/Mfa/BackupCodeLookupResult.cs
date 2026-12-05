namespace Platform.Identity.Models.Mfa;

public sealed record BackupCodeLookupResult(
    bool Exists,
    bool IsUsed,
    DateTimeOffset CreatedAt,
    DateTimeOffset UsedAt,
    bool IsRevoked,
    DateTimeOffset RevokedAt)
{
    public static BackupCodeLookupResult NotFound() =>
        new(
            false,
            false,
            default,
            default,
            false,
            default);
}