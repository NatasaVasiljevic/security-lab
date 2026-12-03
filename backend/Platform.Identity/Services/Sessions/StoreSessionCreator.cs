using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using SessionOptions = Platform.Identity.Options.Sessions.SessionOptions;

namespace Platform.Identity.Services.Sessions;

/// <summary>Connects login to the session store (US-03). Fails closed: a database error means no session.</summary>
public sealed class StoreSessionCreator(
    ISessionStore store,
    IOptions<SessionOptions> sessionOptions,
    ILogger<StoreSessionCreator> logger) : ISessionCreator
{
    private readonly SessionOptions options = sessionOptions.Value;

    public async Task<SessionCreationResult> CreateAsync(Guid userId, AuthLevel level, CancellationToken ct = default)
    {
        // auth_level is stored as a string, so an undefined value such as (AuthLevel)99 would be saved as "99"
        // and only fail later, when the session is read back.
        if (!Enum.IsDefined(level))
        {
            logger.LogError("No session was created: {AuthLevel} is not a defined authentication level.", level);
            return SessionCreationResult.Unavailable;
        }

        try
        {
            var lifetime = level == AuthLevel.Active
                ? options.AbsoluteLifetime
                : options.MfaPendingTimeout;
            // Re-checks the status under a row lock: login read it earlier and it may have changed since (IDN-03).
            var created = await store.CreateForActiveAccountAsync(userId, level, lifetime, ct);
            if (created is null) return SessionCreationResult.AccountNotActive;

            var (token, session) = created.Value;
            return SessionCreationResult.Issued(new IssuedSession(token, session.SessionHandle, session.ExpiresAt));
        }
        catch (Exception ex) when (ex is DbUpdateException or DbException)
        {
            logger.LogError(ex, "The session could not be stored.");
            return SessionCreationResult.Unavailable;
        }
    }
}
