namespace Platform.Identity.Options.PasswordReset;

public sealed class PasswordResetLinkOptions
{
    public const string Section = "PasswordReset";

    public string FrontendUrl { get; set; } = string.Empty;

    public PasswordResetSmtpOptions Smtp { get; set; } = new();
}
