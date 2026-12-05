using System.ComponentModel.DataAnnotations;

namespace Platform.Api.Contracts.Identity;

public sealed record BackupCodeGenerationRequest(
    [property: Required]
    [property: StringLength(128)]
    string CurrentPassword)
{
    public override string ToString() =>
        "BackupCodeGenerationRequest { *** }";
}