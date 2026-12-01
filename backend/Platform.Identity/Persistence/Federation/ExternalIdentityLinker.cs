using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Federation;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Models.Federation;
using Platform.Identity.Services;

namespace Platform.Identity.Persistence.Federation;

/// <summary>
/// IDN-08: maps a validated external identity to exactly one internal account.
/// A database failure is not caught here: <c>FederatedLoginService</c> turns it into <c>LoginOutcome.Unavailable</c>.
/// </summary>
internal sealed class ExternalIdentityLinker(
    PlatformIdentityDbContext db,
    TimeProvider time) : IExternalIdentityLinker
{
    internal const string IssuerSubjectIndex = "ux_external_logins_issuer_subject";
    internal const string AccountIssuerIndex = "ux_external_logins_account_issuer";

    public async Task<FederatedLoginResult> ResolveAsync(ExternalIdentity identity, CancellationToken ct = default)
    {
        if (identity is null)
            return FederatedLoginResult.Refused(FederatedLoginOutcome.InvalidIdentity);

        ct.ThrowIfCancellationRequested();

        if (!ExternalLogin.IsValidIssuer(identity.Issuer) || !ExternalLogin.IsValidSubject(identity.Subject))
            return FederatedLoginResult.Refused(FederatedLoginOutcome.InvalidIdentity);

        var now = time.GetUtcNow();

        // 1. Repeated identity: the link decides, never the e-mail. The status is re-checked by the session store.
        var existing = await FindLinkAsync(identity.Issuer, identity.Subject, ct);
        if (existing is not null)
        {
            existing.RecordLogin(now);
            await db.SaveChangesAsync(ct);
            return await ExistingAsync(existing.AccountId, ct);
        }

        // 2. First login: an unverified e-mail must not give access to someone else's account.
        if (!identity.EmailVerified || string.IsNullOrWhiteSpace(identity.Email))
            return FederatedLoginResult.Refused(FederatedLoginOutcome.EmailNotVerified);

        var email = CredentialVerifier.NormalizeEmail(identity.Email);
        if (email.Length > CredentialVerifier.MaxEmailLength)
            return FederatedLoginResult.Refused(FederatedLoginOutcome.NoMatchingAccount);

        var account = await db.Accounts
            .AsNoTracking()
            .Where(candidate => candidate.Email == email)
            .Select(candidate => new { candidate.Id, candidate.Status, candidate.Role })
            .SingleOrDefaultAsync(ct);

        if (account is null)
            return FederatedLoginResult.Refused(FederatedLoginOutcome.NoMatchingAccount);

        // IDN-03: a blocked or archived account gets no new link. Otherwise the link would stay stored although the
        // session store refuses the login, and would start working the day the account is reactivated.
        if (account.Status != AccountStatus.Active)
            return FederatedLoginResult.Refused(FederatedLoginOutcome.AccountInactive);

        var linkedSubject = await db.ExternalLogins
            .AsNoTracking()
            .Where(login => login.AccountId == account.Id && login.Issuer == identity.Issuer)
            .Select(login => login.Subject)
            .SingleOrDefaultAsync(ct);

        if (linkedSubject is not null)
        {
            // A concurrent first login of this same identity may have linked it after the lookup above.
            return linkedSubject == identity.Subject
                ? FederatedLoginResult.Existing(account.Id, account.Role)
                : FederatedLoginResult.Refused(FederatedLoginOutcome.AccountAlreadyLinked);
        }

        // 3. Insert; the database has the final word on duplicates.
        var link = ExternalLogin.TryCreate(account.Id, identity.Issuer, identity.Subject, now);
        if (link is null)
            return FederatedLoginResult.Refused(FederatedLoginOutcome.InvalidIdentity);

        db.ExternalLogins.Add(link);

        try
        {
            await db.SaveChangesAsync(ct);
            return FederatedLoginResult.New(account.Id, account.Role);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Detach only the failed insert; unrelated tracked entities stay untouched.
            db.Entry(link).State = EntityState.Detached;

            // Either unique index: if this same identity was linked by a concurrent first login,
            // return its account; otherwise another identity of this issuer owns the account.
            var winner = await FindLinkAsync(identity.Issuer, identity.Subject, ct);
            return winner is not null
                ? await ExistingAsync(winner.AccountId, ct)
                : FederatedLoginResult.Refused(FederatedLoginOutcome.AccountAlreadyLinked);
        }
    }

    // SingleOrDefault, not Single: a missing account is an answer, not an InvalidOperationException.
    private async Task<FederatedLoginResult> ExistingAsync(Guid accountId, CancellationToken ct)
    {
        var role = await db.Accounts
            .AsNoTracking()
            .Where(account => account.Id == accountId)
            .Select(account => (AccountRole?)account.Role)
            .SingleOrDefaultAsync(ct);

        return role is { } known
            ? FederatedLoginResult.Existing(accountId, known)
            : FederatedLoginResult.Refused(FederatedLoginOutcome.NoMatchingAccount);
    }

    private Task<ExternalLogin?> FindLinkAsync(string issuer, string subject, CancellationToken ct) =>
        db.ExternalLogins.SingleOrDefaultAsync(login => login.Issuer == issuer && login.Subject == subject, ct);

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: IssuerSubjectIndex or AccountIssuerIndex
        };
}