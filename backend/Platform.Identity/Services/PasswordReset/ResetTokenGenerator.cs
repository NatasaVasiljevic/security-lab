using System.Security.Cryptography;
using System.Text;
using Platform.Identity.Interfaces.PasswordReset;

namespace Platform.Identity.Services.PasswordReset;

public sealed class ResetTokenGenerator :
    IResetTokenGenerator,
    IPasswordResetTokenHasher
{
    private const int TokenByteCount = 32;
    private const int TokenLength = 43;
    private const int HashLength = 64;

    private const string Base64UrlAlphabet =
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

    public string GenerateToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(TokenByteCount);

        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public bool TryComputeHash(string token, out string tokenHash)
    {
        tokenHash = string.Empty;

        if (!IsValidToken(token))
        {
            return false;
        }

        byte[] tokenBytes = Encoding.ASCII.GetBytes(token);
        byte[] hashBytes = SHA256.HashData(tokenBytes);

        tokenHash = Convert.ToHexString(hashBytes);

        return true;
    }

    public bool VerifyHash(string token, string storedHash)
    {
        if (!IsValidHash(storedHash))
        {
            return false;
        }

        if (!TryComputeHash(token, out string computedHash))
        {
            return false;
        }

        byte[] computedBytes = Encoding.ASCII.GetBytes(computedHash);
        byte[] storedBytes = Encoding.ASCII.GetBytes(storedHash);

        return CryptographicOperations.FixedTimeEquals(
            computedBytes,
            storedBytes);
    }

    private static bool IsValidToken(string token)
    {
        if (token is not { Length: TokenLength })
        {
            return false;
        }

        foreach (char character in token)
        {
            if (Base64UrlAlphabet.IndexOf(character) < 0)
            {
                return false;
            }
        }

        // A 32-byte token encodes to 43 Base64URL characters.
        // The final character contains four data bits
        // followed by two zero padding bits.
        int lastCharacterValue =
            Base64UrlAlphabet.IndexOf(token[^1]);

        return lastCharacterValue % 4 == 0;
    }

    private static bool IsValidHash(string hash)
    {
        if (hash is not { Length: HashLength })
        {
            return false;
        }

        foreach (char character in hash)
        {
            bool isHexDigit =
                character is >= '0' and <= '9'
                or >= 'A' and <= 'F';

            if (!isHexDigit)
            {
                return false;
            }
        }

        return true;
    }
}
