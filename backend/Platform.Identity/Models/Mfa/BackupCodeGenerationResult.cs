using System.Text.Json.Serialization;
using Platform.Identity.Enums.Mfa;
using Platform.Identity.Models.Sessions;

namespace Platform.Identity.Models.Mfa;

public sealed class BackupCodeGenerationResult
{
    private BackupCodeGenerationResult(
        BackupCodeGenerationOutcome outcome,
        IReadOnlyList<string> codes,
        RotatedSession? session = default)
    {
        Outcome = outcome;
        Codes = Array.AsReadOnly(codes.ToArray());
        Session = session;
    }

    public BackupCodeGenerationOutcome Outcome { get; }

    public IReadOnlyList<string> Codes { get; }

    [JsonIgnore]
    public RotatedSession? Session { get; }

    public bool IsSuccessful =>
        Outcome == BackupCodeGenerationOutcome.Generated;

    public static BackupCodeGenerationResult Success(
        IReadOnlyList<string> codes)
    {
        return Success(codes, default);
    }

    public static BackupCodeGenerationResult Success(
        IReadOnlyList<string> codes,
        RotatedSession? session)
    {
        if (codes is not { Count: > 0 })
        {
            return Unavailable();
        }

        return new BackupCodeGenerationResult(
            BackupCodeGenerationOutcome.Generated,
            codes,
            session);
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