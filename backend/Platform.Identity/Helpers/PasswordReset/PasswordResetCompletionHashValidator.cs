namespace Platform.Identity.Helpers.PasswordReset;

internal static class PasswordResetCompletionHashValidator
{
    private const int HashLength = 64;

    public static bool IsValid(string tokenHash)
    {
        if (tokenHash is not { Length: HashLength })
        {
            return false;
        }

        foreach (char character in tokenHash)
        {
            bool isDigit =
                character is >= '0' and <= '9';

            bool isUppercaseHex =
                character is >= 'A' and <= 'F';

            if (!isDigit && !isUppercaseHex)
            {
                return false;
            }
        }

        return true;
    }
}
