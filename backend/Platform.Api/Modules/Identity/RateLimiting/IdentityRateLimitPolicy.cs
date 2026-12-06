namespace Platform.Api.Modules.Identity.RateLimiting;

/// <summary>
/// One named IP policy: the window it reads from <see cref="IdentityRateLimitOptions"/> and the audit event of a
/// refusal (<see langword="null"/> when the policy writes none).
/// </summary>
internal sealed record IdentityRateLimitPolicy(
    string Name,
    Func<IdentityRateLimitOptions, WindowLimit> Window,
    ThrottledRequestAudit? Audit);

/// <summary>
/// The single list of IP policies. Registration, <c>Retry-After</c> and the refusal audit all read it, so a new
/// policy is one entry here and no switch elsewhere has to learn about it.
/// </summary>
internal static class IdentityRateLimitPolicyCatalog
{
    public static IdentityRateLimitPolicy Login { get; } =
        new(RateLimitPolicies.Login, static options => options.Login, ThrottledRequestAudit.Login);

    public static IReadOnlyList<IdentityRateLimitPolicy> All { get; } =
    [
        Login,
        new(RateLimitPolicies.PasswordReset, static options => options.PasswordReset, Audit: null),
        new(RateLimitPolicies.PasswordChange, static options => options.PasswordChange, Audit: default),
        new(RateLimitPolicies.AccountStatusChange, static options => options.AccountStatusChange, Audit: null),
        new(RateLimitPolicies.AccountCreate, static options => options.AccountCreate, Audit: null),
        new(RateLimitPolicies.MfaVerify, static options => options.MfaVerify, ThrottledRequestAudit.Mfa),
        new(RateLimitPolicies.BackupCodeGenerate, static options => options.BackupCodeGenerate, Audit: default),
    ];

    private static readonly IReadOnlyDictionary<string, IdentityRateLimitPolicy> ByName =
        All.ToDictionary(policy => policy.Name, StringComparer.Ordinal);

    /// <summary>The policy with this name, or <see langword="null"/> for a name that is not an IP policy.</summary>
    public static IdentityRateLimitPolicy? Find(string? name) =>
        name is not null && ByName.TryGetValue(name, out var policy) ? policy : null;
}
