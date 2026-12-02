using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using SessionOptions = Platform.Identity.Options.Sessions.SessionOptions;
using Platform.Identity.Persistence;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Audit;

namespace Platform.Identity.Services.Sessions;

public sealed class SessionManager(
    PlatformIdentityDbContext db,
    IOptions<SessionOptions> sessionOptions,
    IMfaPolicy mfaPolicy,
    IdentityAuditProducer audit,
    ICorrelationContext correlation,
    TimeProvider? timeProvider = null) : ISessionManager
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly SessionOptions options = sessionOptions.Value;

    public async Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default)
    {
        if (userId == Guid.Empty) return 0;

        var sessions = await db.Sessions
            .Where(session => session.UserId == userId && session.RevokedAt == null)
            .ToListAsync(ct);

        if (sessions.Count == 0) return 0;

        var now = clock.GetUtcNow();
        foreach (var session in sessions)
            session.Revoke(now);

        await db.SaveChangesAsync(ct);
        return sessions.Count;
    }

    public async Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default)
    {
        if (ownerUserId == Guid.Empty || sessionHandle == Guid.Empty) return false;

        var session = await db.Sessions.FirstOrDefaultAsync(
            candidate => candidate.SessionHandle == sessionHandle && candidate.UserId == ownerUserId,
            ct);

        if (session is null) return false;

        session.Revoke(clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return true;
    }

    public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
        CheckAsync(token, recordActivity: true, ct);

    // US-15: the CSRF check asks whether the session is valid before it refuses a request. A refused request must
    // not count as activity (US-14 inactivity), so this runs the same checks without Touch.
    public Task<ValidateSession?> PeekAsync(string token, CancellationToken ct = default) =>
        CheckAsync(token, recordActivity: false, ct);

    private async Task<ValidateSession?> CheckAsync(string token, bool recordActivity, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;

        var tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        var session = await db.Sessions.FirstOrDefaultAsync(
            candidate => candidate.TokenHash == tokenHash,
            ct);

        var now = clock.GetUtcNow();
        if (session is null)
            return null;

        var activityTimeout = options.ActivityTimeout;
        var mfaPendingTimeout = options.MfaPendingTimeout;
        if (!session.IsActiveAt(now, activityTimeout, mfaPendingTimeout))
        {
            if (session.RevokedAt is null &&
                session.ExpiresAt > now &&
                session.HasExceededInactivityTimeoutAt(now, activityTimeout, mfaPendingTimeout))
            {
                session.Revoke(now);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException)
                {
                    db.Entry(session).State = EntityState.Detached;
                }
            }

            return null;
        }

        // SEC-03 / IDN-03: a blocked or archived account is refused on its very next request, even if a session
        // was created after the revocation (a login that raced with the status change).
        var account = await db.Accounts
            .Where(account => account.Id == session.UserId)
            .Select(account => new
            {
                account.Status,
                account.Role,
                MfaEnabled = db.MfaCredentials.Any(credentials =>
                    credentials.UserId == account.Id && credentials.MfaEnabled)
            })
            .SingleOrDefaultAsync(ct);
        if (account?.Status != AccountStatus.Active) return null;

        if (session.AuthLevel == AuthLevel.Active &&
            mfaPolicy.IsRequiredFor(account.Role) &&
            !account.MfaEnabled)
        {
            session.Revoke(now);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.Entry(session).State = EntityState.Detached;
                return null;
            }

            // Persist the security decision before auditing; audit unavailability must not preserve an MFA-invalid session.
            await audit.SessionRevokedByMfaPolicyAsync(
                session.UserId,
                correlation.CorrelationId ?? Guid.NewGuid().ToString("N"),
                CancellationToken.None);
            return null;
        }

        if (recordActivity)
        {
            session.Touch(now);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.Entry(session).State = EntityState.Detached;
                return null;
            }
        }

        return new ValidateSession(session.SessionHandle, session.UserId, session.AuthLevel);
    }

    public async Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default)
    {
        if (userId == Guid.Empty) return new List<SessionInfo>();

        var now = clock.GetUtcNow();
        var activityTimeout = options.ActivityTimeout;
        var mfaPendingTimeout = options.MfaPendingTimeout;

        var candidates = await db.Sessions
            .AsNoTracking()
            // IDN-07 lists the sessions the user currently has access from. An MfaPending session (password
            // accepted, second factor not yet, IDN-06) gives no access, so it is not listed.
            .Where(session =>
                session.UserId == userId &&
                session.AuthLevel == AuthLevel.Active &&
                session.RevokedAt == null &&
                session.ExpiresAt > now)
            .ToListAsync(ct);

        // US-14: the inactivity rule is the C# Session.IsActiveAt, which EF cannot translate, so it runs in memory.
        return candidates
            .Where(session => session.IsActiveAt(now, activityTimeout, mfaPendingTimeout))
            .Select(session => new SessionInfo(
                session.SessionHandle,
                session.CreatedAt,
                session.LastActivityAt,
                session.ExpiresAt))
            .ToList();
    }
}
