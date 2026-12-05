using Platform.Identity.Enums.Mfa;

namespace Platform.Identity.Models.Mfa;

public sealed class BackupCodeGenerationResult
{
    private BackupCodeGenerationResult(
        BackupCodeGenerationOutcome outcome,
        IReadOnlyList<string> codes)
    {
        Outcome = outcome;
        Codes = Array.AsReadOnly(codes.ToArray());
    }

    public BackupCodeGenerationOutcome Outcome { get; }

    public IReadOnlyList<string> Codes { get; }

    public bool IsSuccessful =>
        Outcome == BackupCodeGenerationOutcome.Generated;

    public static BackupCodeGenerationResult Success(
        IReadOnlyList<string> codes)
    {
        if (codes is not { Count: > 0 })
        {
            return Unavailable();
        }

        return new BackupCodeGenerationResult(
            BackupCodeGenerationOutcome.Generated,
            codes);
    }

    public static BackupCodeGenerationResult Rejected() =>
        new(
            BackupCodeGenerationOutcome.Rejected,
            Array.Empty<string>());

    public static BackupCodeGenerationResult Unavailable() =>
        new(
            BackupCodeGenerationOutcome.Unavailable,
            Array.Empty<string>());

    public override string ToString() =>
        $"{nameof(BackupCodeGenerationResult)}: {Outcome}";
}