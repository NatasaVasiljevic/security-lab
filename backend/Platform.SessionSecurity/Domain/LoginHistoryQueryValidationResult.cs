// IDN-22 TIM 09
namespace Platform.SessionSecurity.Domain;

/// <summary>
/// IDN-22: outcome of <see cref="LoginHistoryQueryValidator"/>. A valid result carries the
/// normalized <see cref="LoginHistorySearchWindow"/>; an invalid one carries only the code.
/// </summary>
public sealed record LoginHistoryQueryValidationResult
{
    private LoginHistoryQueryValidationResult(string code, LoginHistorySearchWindow? window)
    {
        Code = code;
        Window = window;
    }

    public bool IsValid => Window is not null;

    /// <summary>One of <see cref="LoginHistoryCodes"/>.</summary>
    public string Code { get; }

    public LoginHistorySearchWindow? Window { get; }

    /// <summary>A valid result without a window is impossible, so it is reported as an invalid request (fail-closed, #323).</summary>
    public static LoginHistoryQueryValidationResult Valid(LoginHistorySearchWindow? window) =>
        window is null
            ? Invalid(LoginHistoryCodes.InvalidRequest)
            : new(LoginHistoryCodes.Ok, window);

    /// <summary>A missing code or the success code is reported as an invalid request (fail-closed, #323).</summary>
    public static LoginHistoryQueryValidationResult Invalid(string? code) =>
        string.IsNullOrWhiteSpace(code) || code == LoginHistoryCodes.Ok
            ? new(LoginHistoryCodes.InvalidRequest, null)
            : new(code, null);
}
