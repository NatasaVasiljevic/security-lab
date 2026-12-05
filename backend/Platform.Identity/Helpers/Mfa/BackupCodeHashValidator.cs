namespace Platform.Identity.Helpers.Mfa;

internal static class BackupCodeHashValidator
{
    private const int HashLength = 64;

    internal static bool IsValid(string codeHash)
    {
        if (codeHash is not { Length: HashLength })
        {
            return false;
        }

        foreach (char character in codeHash)
        {
            bool isDigit =
                character >= '0' && character <= '9';

            bool isUppercaseHex =
                character >= 'A' && character <= 'F';

            if (!isDigit && !isUppercaseHex)
            {
                return false;
            }
        }

        return true;
    }
}