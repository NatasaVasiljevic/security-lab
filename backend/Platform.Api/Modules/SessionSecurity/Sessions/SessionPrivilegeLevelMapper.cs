using Platform.Identity.Enums;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Sessions;

/// <summary>
/// IDN-11 (D3): maps session levels between Platform.Identity and Platform.SessionSecurity.
/// Identity has no level above <see cref="AuthLevel.Active"/>, so <see cref="SessionPrivilegeLevel.Elevated"/>
/// is stored as Active (documented limitation). A rotation never stores a pre-authentication session.
/// </summary>
internal static class SessionPrivilegeLevelMapper
{
    // Mapped by name, never by numeric cast: a cast would store Elevated (2) as a value Identity does not
    // define (StoreSessionCreator rejects an undefined AuthLevel for the same reason).
    // #323: an unknown level is false, never an error; the store treats it as an unknown session (fail-closed).
    public static bool TryToCore(AuthLevel level, out SessionPrivilegeLevel result)
    {
        result = level switch
        {
            AuthLevel.MfaPending => SessionPrivilegeLevel.PreAuthentication,
            AuthLevel.Active => SessionPrivilegeLevel.Authenticated,
            _ => default,
        };

        return level is AuthLevel.MfaPending or AuthLevel.Active;
    }

    // PreAuthentication is refused: SessionRotationService rejects it before the store, so false here is a
    // programming error of the caller and the store answers InvalidReplacement.
    public static bool TryToIdentity(SessionPrivilegeLevel level, out AuthLevel result)
    {
        var known = level is SessionPrivilegeLevel.Authenticated or SessionPrivilegeLevel.Elevated;
        result = known ? AuthLevel.Active : default;
        return known;
    }
}
