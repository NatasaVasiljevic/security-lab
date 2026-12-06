using System.ComponentModel.DataAnnotations;

namespace Platform.Api.Contracts.Identity;

public sealed class BackupCodeGenerationRequest
{
    public BackupCodeGenerationRequest(string currentPassword)
    {
        CurrentPassword = currentPassword;
    }

    [Required]
    [StringLength(128)]
    public string CurrentPassword { get; }

    public override string ToString() =>
        "BackupCodeGenerationRequest { *** }";
}