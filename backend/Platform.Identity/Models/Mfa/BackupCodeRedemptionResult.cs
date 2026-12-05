using Platform.Identity.Enums.Mfa;

namespace Platform.Identity.Models.Mfa;

public sealed record BackupCodeRedemptionResult
{
    private BackupCodeRedemptionResult(
        BackupCodeRedemptionOutcome outcome,
        string message)
    {
        Outcome = outcome;
        Message = message;
    }

    public BackupCodeRedemptionOutcome Outcome { get; }

    public string Message { get; }

    public bool IsSuccessful =>
        Outcome == BackupCodeRedemptionOutcome.Redeemed;

    public static BackupCodeRedemptionResult Success() =>
        new(
            BackupCodeRedemptionOutcome.Redeemed,
            "Rezervni MFA kod je uspesno iskoriscen.");

    public static BackupCodeRedemptionResult Rejected() =>
        new(
            BackupCodeRedemptionOutcome.Rejected,
            "Rezervni MFA kod nije validan ili vise ne vazi.");

    public static BackupCodeRedemptionResult Unavailable() =>
        new(
            BackupCodeRedemptionOutcome.Unavailable,
            "Usluga rezervnih MFA kodova trenutno nije dostupna.");
}