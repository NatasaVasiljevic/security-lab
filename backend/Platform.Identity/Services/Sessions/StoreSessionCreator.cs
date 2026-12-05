using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Sessions;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Credentials;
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

    public Task<SessionCreationResult> CreateAsync(Guid userId, AuthLevel level, CancellationToken ct = default) =>
        CreateCoreAsync(
            level,
            async lifetime =>
            {
                // Re-checks the status under a row lock: login read it earlier and it may have changed since (IDN-03).
                (string RawToken, Session Session)? created =
                    await store.CreateForActiveAccountAsync(userId, level, lifetime, ct);

                return created is { } stored
                    ? StoredSessionCreation.Issued(stored)
                    : StoredSessionCreation.AccountNotActive;
            });

    public Task<SessionCreationResult> CreateForVerifiedCredentialsAsync(
        VerifiedCredentialStamp stamp, AuthLevel level, CancellationToken ct = default) =>
        // Re-checks status and password hash under one row lock, in the transaction that stores the session (#524).
        CreateCoreAsync(level, lifetime => store.CreateForVerifiedCredentialsAsync(stamp, level, lifetime, ct));

    private async Task<SessionCreationResult> CreateCoreAsync(
        AuthLevel level, Func<TimeSpan, Task<StoredSessionCreation>> createInStore)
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
            TimeSpan lifetime = level == AuthLevel.Active
                ? options.AbsoluteLifetime
                : options.MfaPendingTimeout;

            StoredSessionCreation stored = await createInStore(lifetime);

            switch (stored.Outcome)
            {
                case SessionCreationOutcome.Created when stored.Created is { } created:
                    return SessionCreationResult.Issued(new IssuedSession(
                        created.RawToken, created.Session.SessionHandle, created.Session.ExpiresAt));
                case SessionCreationOutcome.AccountNotActive:
                    return SessionCreationResult.AccountNotActive;
                case SessionCreationOutcome.CredentialsOutdated:
                    return SessionCreationResult.CredentialsOutdated;
                default:
                    logger.LogError("The session store returned an unexpected outcome {Outcome}.", stored.Outcome);
                    return SessionCreationResult.Unavailable;
            }
        }
        catch (Exception ex) when (ex is DbUpdateException or DbException)
        {
            logger.LogError(ex, "The session could not be stored.");
            return SessionCreationResult.Unavailable;
        }
    }
}
