namespace Platform.Api.Contracts.Identity;

public sealed class BackupCodeGenerationResponse
{
    public BackupCodeGenerationResponse(
        IReadOnlyList<string> codes)
    {
        Codes = Array.AsReadOnly(codes.ToArray());
    }

    public IReadOnlyList<string> Codes { get; }

    public override string ToString() =>
        "BackupCodeGenerationResponse { *** }";
}