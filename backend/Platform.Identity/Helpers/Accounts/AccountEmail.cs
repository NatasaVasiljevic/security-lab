using System.Globalization;
using System.Net.Mail;
using System.Text;
using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Helpers.Accounts;

/// <summary>IDN-01: the e-mail is the account identifier. Pure functions, no state.</summary>
internal static class AccountEmail
{
    /// <summary>RFC 5321: a forward path is at most 256 octets, so an address is at most 254 characters.</summary>
    public const int MaxLength = 254;

    /// <summary>The same normalization login (IDN-02) and the OIDC linker (IDN-08) use, so all three find one account.</summary>
    public static string Normalize(string? email) => CredentialVerifier.NormalizeEmail(email ?? string.Empty);

    /// <summary>Expects a normalized address. Refuses display names ("Name &lt;a@b&gt;") and invisible characters.</summary>
    public static bool IsValid(string normalizedEmail) =>
        normalizedEmail.Length is > 0 and <= MaxLength
        && !ContainsInvisibleCharacters(normalizedEmail)
        && MailAddress.TryCreate(normalizedEmail, out var parsed)
        && parsed.Address == normalizedEmail;

    // Zero-width and control characters would make two addresses look the same to a person but not to the database.
    private static bool ContainsInvisibleCharacters(string email)
    {
        foreach (var rune in email.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Format or UnicodeCategory.Control || Rune.IsWhiteSpace(rune))
                return true;
        }

        return false;
    }
}