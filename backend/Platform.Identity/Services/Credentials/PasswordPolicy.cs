using Platform.Identity.Interfaces.Credentials;

namespace Platform.Identity.Services.Credentials;

/// <summary>IDN-01: at least 12 and at most 128 characters, upper and lower case letter, digit and special character.</summary>
public sealed class PasswordPolicy : IPasswordPolicy
{
    public const int MinLength = 12;

    // The same limit login checks, so every password that is accepted here can also be used to log in.
    public const int MaxLength = CredentialVerifier.MaxPasswordLength;

    public IReadOnlyList<string> Check(string? password)
    {
        if (string.IsNullOrEmpty(password))
            return ["Lozinka je obavezna."];

        // A too long password is refused before the other rules, so no work is done on a huge input.
        if (password.Length > MaxLength)
            return [$"Lozinka može imati najviše {MaxLength} karaktera."];

        var errors = new List<string>();
        if (password.Length < MinLength)
            errors.Add($"Lozinka mora imati najmanje {MinLength} karaktera.");
        if (!password.Any(char.IsUpper))
            errors.Add("Lozinka mora sadržati veliko slovo.");
        if (!password.Any(char.IsLower))
            errors.Add("Lozinka mora sadržati malo slovo.");
        if (!password.Any(char.IsDigit))
            errors.Add("Lozinka mora sadržati broj.");
        if (password.All(char.IsLetterOrDigit))
            errors.Add("Lozinka mora sadržati specijalan znak.");

        return errors;
    }
}