namespace Platform.Api.Contracts.Identity;

/// <summary>IDN-06 (#252): the current password of the session's account, checked before enrollment starts.</summary>
public sealed record MfaEnrollRequest(string? Password)
{
    // At Trace level MVC logs action arguments with ToString(), and the generated record ToString() prints every
    // property. Keep the step-up password out of the log (AUD-03, SEC-02).
    public override string ToString() => "MfaEnrollRequest { *** }";
}
