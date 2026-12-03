namespace Platform.Identity.Entities;

/// <summary>
/// IDN-08: one external OIDC identity (issuer + subject) linked to exactly one internal account.
/// The pair (Issuer, Subject) is unique, so a repeated identity always maps to the same account.
/// </summary>
public sealed class ExternalLogin
{
    public const int MaxIssuerLength = 512;
    public const int MaxSubjectLength = 255; // OIDC Core: sub is at most 255 ASCII characters

    private ExternalLogin() { } // EF Core

    private ExternalLogin(Guid id, Guid accountId, string issuer, string subject, DateTimeOffset linkedAt)
    {
        Id = id;
        AccountId = accountId;
        Issuer = issuer;
        Subject = subject;
        LinkedAt = linkedAt;
        LastLoginAt = linkedAt;
    }

    /// <summary>
    /// The only way to build a link. Returns null for an invalid issuer or subject instead of throwing
    /// (Result pattern, Platform.Identity/AGENTS.md section 7).
    /// </summary>
    public static ExternalLogin? TryCreate(Guid accountId, string? issuer, string? subject, DateTimeOffset linkedAt) =>
        IsValidIssuer(issuer) && IsValidSubject(subject) && accountId != Guid.Empty
            ? new ExternalLogin(Guid.NewGuid(), accountId, issuer!, subject!, linkedAt)
            : null;

    public static bool IsValidIssuer(string? issuer) => IsValidKey(issuer, MaxIssuerLength);

    public static bool IsValidSubject(string? subject) => IsValidKey(subject, MaxSubjectLength);

    public Guid Id { get; private set; }
    public Guid AccountId { get; private set; }

    /// <summary>The "iss" claim, exactly as validated by the OIDC handler (case-sensitive).</summary>
    public string Issuer { get; private set; } = default!;

    /// <summary>The "sub" claim. Stable per issuer; never reassigned by the provider.</summary>
    public string Subject { get; private set; } = default!;

    public DateTimeOffset LinkedAt { get; private set; }
    public DateTimeOffset LastLoginAt { get; private set; }

    public void RecordLogin(DateTimeOffset now) => LastLoginAt = now;

    private static bool IsValidKey(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;
}