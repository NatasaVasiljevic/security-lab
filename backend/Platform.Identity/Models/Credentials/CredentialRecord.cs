using Platform.Identity.Enums;

namespace Platform.Identity.Models.Credentials;

/// <param name="Role">No default: a place that forgets the role would silently get Student, which needs no MFA.</param>
public sealed record CredentialRecord(
    Guid AccountId,
    AccountStatus Status,
    string? PasswordHash,
    AccountRole Role,
    int FailedLoginCount = 0,
    DateTimeOffset? LockoutEnd = null);
