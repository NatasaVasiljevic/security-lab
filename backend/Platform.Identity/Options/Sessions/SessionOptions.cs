using Microsoft.Extensions.Options;

namespace Platform.Identity.Options.Sessions;

/// <summary>
/// US-14: absolute lifetime and inactivity timeouts of a server-side session, section <c>Session</c>. The values
/// in code are the defaults outside Development; see docs/DEVELOPMENT.md for the <c>Session__*</c> keys.
/// </summary>
public sealed class SessionOptions
{
    public const string Section = "Session";
    public int AbsoluteLifetimeMinutes { get; set; } = 480;
    public int ActivityTimeoutMinutes { get; set; } = 45;
    public int MfaPendingTimeoutMinutes { get; set; } = 5;

    // Read-only, so the configuration binder ignores them; every caller converts the minutes the same way.
    public TimeSpan AbsoluteLifetime => TimeSpan.FromMinutes(AbsoluteLifetimeMinutes);
    public TimeSpan ActivityTimeout => TimeSpan.FromMinutes(ActivityTimeoutMinutes);
    public TimeSpan MfaPendingTimeout => TimeSpan.FromMinutes(MfaPendingTimeoutMinutes);
}

/// <summary>US-14: an invalid session timeout stops the service from starting.</summary>
public sealed class SessionOptionsValidator : IValidateOptions<SessionOptions>
{
    public const string NotPositive = "All session timeout values must be positive.";
    public const string MfaPendingNotShorter = "MFA pending timeout must be less than the activity timeout.";
    public const string ActivityExceedsLifetime = "Activity timeout must not exceed the absolute session lifetime.";

    public ValidateOptionsResult Validate(string? name, SessionOptions options)
    {
        var errors = new List<string>();

        if (options.AbsoluteLifetimeMinutes <= 0 ||
            options.ActivityTimeoutMinutes <= 0 ||
            options.MfaPendingTimeoutMinutes <= 0)
        {
            errors.Add(NotPositive);
        }

        if (options.MfaPendingTimeoutMinutes >= options.ActivityTimeoutMinutes)
        {
            errors.Add(MfaPendingNotShorter);
        }

        if (options.ActivityTimeoutMinutes > options.AbsoluteLifetimeMinutes)
        {
            errors.Add(ActivityExceedsLifetime);
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
