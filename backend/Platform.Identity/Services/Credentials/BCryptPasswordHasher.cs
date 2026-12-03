using System.Text.RegularExpressions;
using BCrypt.Net;
using Platform.Identity.Interfaces.Credentials;

namespace Platform.Identity.Services.Credentials;

public sealed partial class BCryptPasswordHasher : IPasswordHasher
{
    private const int DefaultWorkFactor = 12;

    private readonly int _workFactor;

    // Valid hash of a random password nobody knows. Only used to burn the same time as a real check. Built in the
    // constructor, not on first use: otherwise the first unknown e-mail would pay for hashing it as well as for the
    // check. The hasher is a singleton (IdentityModule), so the cost is paid once, by the first request that resolves
    // it: usually the CSRF token request (AuthController needs ILoginService), else a login, an MFA request, an
    // account registration or the development seeder at startup.
    private readonly string _dummyHash;

    public BCryptPasswordHasher()
        : this(DefaultWorkFactor)
    {
    }

    // A lower cost is for tests only (InternalsVisibleTo). DI uses public constructors, so the app gets the default.
    internal BCryptPasswordHasher(int workFactor)
    {
        _workFactor = workFactor;
        _dummyHash = BCrypt.Net.BCrypt.EnhancedHashPassword(Guid.NewGuid().ToString("N"), _workFactor);
    }

    // Enhanced = SHA-384 pre-hash, so passwords longer than 72 bytes are not silently truncated.
    public string Hash(string password) => BCrypt.Net.BCrypt.EnhancedHashPassword(password, _workFactor);

    public bool Verify(string password, string? passwordHash)
    {
        if (passwordHash is not null && BCryptHashShape().IsMatch(passwordHash)
            && TryVerify(password, passwordHash, out var matches))
            return matches;

        // No hash, one that is not shaped like BCrypt, or one BCrypt cannot parse: the same work against the dummy
        // hash, and never a match.
        TryVerify(password, _dummyHash, out _);
        return false;
    }

    private static bool TryVerify(string password, string hash, out bool matches)
    {
        try
        {
            matches = BCrypt.Net.BCrypt.EnhancedVerify(password, hash);
            return true;
        }
        // Backstop for a hash that passes the shape check but still breaks the parser. Library exceptions only.
        catch (Exception e) when (e is SaltParseException or ArgumentException or FormatException
                                      or IndexOutOfRangeException)
        {
            matches = false;
            return false;
        }
    }

    // $2$ or $2[abxy]$, a two-digit cost, then 22 salt and 31 hash characters. [0-9] and not \d, because \d also
    // matches Unicode digits such as full-width ones; \z and not $, because $ also matches before a trailing newline.
    [GeneratedRegex(@"^\$2[abxy]?\$[0-9]{2}\$[./A-Za-z0-9]{53}\z")]
    private static partial Regex BCryptHashShape();
}
