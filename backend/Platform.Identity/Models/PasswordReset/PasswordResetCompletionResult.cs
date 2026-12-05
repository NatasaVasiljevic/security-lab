using Platform.Identity.Enums.PasswordReset;

namespace Platform.Identity.Models.PasswordReset;

public sealed record PasswordResetCompletionResult
{
    public PasswordResetCompletionOutcome Outcome { get; }

    public string Message { get; }

    public IReadOnlyList<string> PasswordErrors { get; }

    public bool IsSuccessful =>
        Outcome == PasswordResetCompletionOutcome.Completed;

    private PasswordResetCompletionResult(
        PasswordResetCompletionOutcome outcome,
        string message,
        IReadOnlyList<string> passwordErrors)
    {
        Outcome = outcome;
        Message = message;
        PasswordErrors = passwordErrors;
    }

    public static PasswordResetCompletionResult Success()
    {
        return new PasswordResetCompletionResult(
            PasswordResetCompletionOutcome.Completed,
            "Lozinka je uspesno resetovana.",
            Array.Empty<string>());
    }

    public static PasswordResetCompletionResult Rejected()
    {
        return new PasswordResetCompletionResult(
            PasswordResetCompletionOutcome.Rejected,
            "Reset token nije validan ili vise ne vazi.",
            Array.Empty<string>());
    }

    public static PasswordResetCompletionResult InvalidPassword(
        IReadOnlyList<string> errors)
    {
        return new PasswordResetCompletionResult(
            PasswordResetCompletionOutcome.InvalidPassword,
            "Nova lozinka ne ispunjava bezbednosne zahteve.",
            Array.AsReadOnly(errors.ToArray()));
    }

    public static PasswordResetCompletionResult Unavailable()
    {
        return new PasswordResetCompletionResult(
            PasswordResetCompletionOutcome.Unavailable,
            "Resetovanje lozinke trenutno nije dostupno.",
            Array.Empty<string>());
    }
}
