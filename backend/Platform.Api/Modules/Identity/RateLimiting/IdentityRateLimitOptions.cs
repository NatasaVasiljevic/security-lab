using Microsoft.Extensions.Options;

namespace Platform.Api.Modules.Identity.RateLimiting;

/// <summary>
/// Pragovi limita. Čitaju se iz konfiguracije/okruženja (ADM-04), npr. <c>RateLimiting__Login__PermitLimit=10</c>.
/// </summary>
public sealed class IdentityRateLimitOptions
{
    public const string Section = "RateLimiting";

    public WindowLimit Login { get; set; } = new() { PermitLimit = 30, WindowSeconds = 60 };
    public WindowLimit PasswordReset { get; set; } = new() { PermitLimit = 10, WindowSeconds = 900 };
    public WindowLimit PasswordChange { get; set; } = new() { PermitLimit = 10, WindowSeconds = 900 };
    public WindowLimit PasswordChangePerAccount { get; set; } = new() { PermitLimit = 10, WindowSeconds = 900 };
    public WindowLimit BackupCodeGenerate { get; set; } = new() { PermitLimit = 10, WindowSeconds = 900 };
    public WindowLimit BackupCodeGeneratePerAccount { get; set; } = new() { PermitLimit = 10, WindowSeconds = 900 };
    public WindowLimit AccountStatusChange { get; set; } = new() { PermitLimit = 20, WindowSeconds = 60 };

    /// <summary>
    /// IDN-01: account creation by an administrator. Counted per client IP after the Access check, so only an
    /// authorized administrator's requests count; 20 per minute is far above manual use and stops scripted bulk creation.
    /// </summary>
    public WindowLimit AccountCreate { get; set; } = new() { PermitLimit = 20, WindowSeconds = 60 };

    /// <summary>
    /// Per client IP, across all accounts. The per-account MFA lockout (<c>Identity:Mfa:Lockout</c>) stays the
    /// guard for one account; this limit stops one client from trying codes for many pending sessions.
    /// 20 per 5 minutes leaves room for many users behind one address (NAT) entering a code at the same time;
    /// against a 6-digit code it is still a negligible number of guesses.
    /// </summary>
    public WindowLimit MfaVerify { get; set; } = new() { PermitLimit = 20, WindowSeconds = 300 };
}

public sealed class WindowLimit
{
    public int PermitLimit { get; set; }
    public int WindowSeconds { get; set; }
}

/// <summary>Neispravna konfiguracija zaustavlja pokretanje umesto da limiter tiho ne radi.</summary>
public sealed class IdentityRateLimitOptionsValidator : IValidateOptions<IdentityRateLimitOptions>
{
    public const int MaxPermitLimit = 10_000;
    public const int MaxWindowSeconds = 86_400;

    public ValidateOptionsResult Validate(string? name, IdentityRateLimitOptions options)
    {
        var errors = new List<string>();
        CheckLimit(errors, nameof(options.Login), options.Login);
        CheckLimit(errors, nameof(options.PasswordReset), options.PasswordReset);
        CheckLimit(errors, nameof(options.PasswordChange), options.PasswordChange);
        CheckLimit(errors, nameof(options.PasswordChangePerAccount), options.PasswordChangePerAccount);
        CheckLimit(errors, nameof(options.AccountStatusChange), options.AccountStatusChange);
        CheckLimit(errors, nameof(options.AccountCreate), options.AccountCreate);
        CheckLimit(errors, nameof(options.MfaVerify), options.MfaVerify);
        CheckLimit(errors, nameof(options.BackupCodeGenerate), options.BackupCodeGenerate);
        CheckLimit(errors, nameof(options.BackupCodeGeneratePerAccount), options.BackupCodeGeneratePerAccount);

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private static void CheckLimit(List<string> errors, string name, WindowLimit? limit)
    {
        if (limit is null) { errors.Add($"RateLimiting:{name} nije podesen."); return; }
        if (limit.PermitLimit is < 1 or > MaxPermitLimit)
            errors.Add($"RateLimiting:{name}:PermitLimit mora biti izmedju 1 i {MaxPermitLimit}.");
        if (limit.WindowSeconds is < 1 or > MaxWindowSeconds)
            errors.Add($"RateLimiting:{name}:WindowSeconds mora biti izmedju 1 i {MaxWindowSeconds}.");
    }
}
