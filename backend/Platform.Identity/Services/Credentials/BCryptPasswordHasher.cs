using BCrypt.Net;
using Platform.Identity.Interfaces.Credentials;

namespace Platform.Identity.Services.Credentials;

public sealed class BCryptPasswordHasher : IPasswordHasher
{
    private const int DefaultWorkFactor = 12;

    private readonly int _workFactor;

    // Valid hash of a random password nobody knows. Only used to burn the same time as a real check.
    private readonly Lazy<string> _dummyHash;

    public BCryptPasswordHasher()
        : this(DefaultWorkFactor)
    {
    }

    // A lower cost is for tests only (InternalsVisibleTo). DI uses public constructors, so the app gets the default.
    internal BCryptPasswordHasher(int workFactor)
    {
        _workFactor = workFactor;
        _dummyHash = new(() => BCrypt.Net.BCrypt.EnhancedHashPassword(Guid.NewGuid().ToString("N"), _workFactor));
    }

    // Enhanced = SHA-384 pre-hash, so passwords longer than 72 bytes are not silently truncated.
    public string Hash(string password) => BCrypt.Net.BCrypt.EnhancedHashPassword(password, _workFactor);

    public bool Verify(string password, string? passwordHash)
    {
        try
        {
            var matches = BCrypt.Net.BCrypt.EnhancedVerify(password, passwordHash ?? _dummyHash.Value);
            return matches && passwordHash is not null;
        }
        catch (Exception e) when (e is SaltParseException or ArgumentException)
        {
            return false;
        }
    }
}
