using Platform.Api.Middleware;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using SessionIdentityContextContract = Platform.Identity.Interfaces.Sessions.IIdentityContext;

namespace Platform.Api.Modules.Competencies;

internal readonly record struct Prg04IdentityResult(bool IsAuthenticated, Guid UserId)
{
    public static Prg04IdentityResult Unauthenticated => default;
}

// Used by PRG-04's central subject provider and handlers. In Development the shared session middleware skips
// /api/laboratories, so validate its cookie here if it supplied no trusted session.
public sealed class Prg04SessionIdentity(
    SessionIdentityContextContract identity,
    ISessionManager sessions,
    IAccountStatusReader accounts)
{
    internal async Task<Prg04IdentityResult> ResolveAsync(HttpContext http, CancellationToken cancellationToken)
    {
        var caller = identity.Current;
        Guid id;
        if (caller is { IsAuthenticated: true, Level: AuthLevel.Active,
            UserId: { } currentId, CurrentSessionHandle: { } handle } &&
            currentId != Guid.Empty && handle != Guid.Empty)
        {
            id = currentId;
        }
        else
        {
            // Never replace an already rejected/partial identity with request headers.
            if (caller is not null) return Prg04IdentityResult.Unauthenticated;
            var token = http.Request.Cookies[SessionCookie.Name];
            if (string.IsNullOrWhiteSpace(token)) return Prg04IdentityResult.Unauthenticated;
            ValidateSession? session = await sessions.ValidateAsync(token, cancellationToken);
            if (session is not { Level: AuthLevel.Active } ||
                session.UserId == Guid.Empty || session.Handle == Guid.Empty)
                return Prg04IdentityResult.Unauthenticated;
            http.Items[SessionCheckMiddleware.SessionItemKey] = session;
            id = session.UserId;
        }

        var account = await accounts.FindAsync(id, cancellationToken);
        return account is { Status: AccountStatus.Active } && account.Id == id
            ? new(true, id)
            : Prg04IdentityResult.Unauthenticated;
    }
}

