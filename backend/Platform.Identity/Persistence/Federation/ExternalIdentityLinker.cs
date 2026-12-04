using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Federation;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Models.Federation;
using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Persistence.Federation;

/// <summary>
/// IDN-08: maps a validated external identity to exactly one internal account.
/// First-time linking uses a transaction and an account row lock to prevent
/// concurrent account status changes between validation and link creation.
/// A verified e-mail links only a Student account; any other role needs the
/// exact (issuer, subject) approved in advance (IFederatedLinkApproval).
/// Infrastructure failures are handled by FederatedLoginService.
/// </summary>
internal sealed class ExternalIdentityLinker(
    PlatformIdentityDbContext db,
    TimeProvider time,
    IFederatedLinkApproval approval) : IExternalIdentityLinker
{
    internal const string IssuerSubjectIndex =
        "ux_external_logins_issuer_subject";

    internal const string AccountIssuerIndex =
        "ux_external_logins_account_issuer";

    public async Task<FederatedLoginResult> ResolveAsync(
        ExternalIdentity identity,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (identity is null)
        {
            return FederatedLoginResult.Refused(
                FederatedLoginOutcome.InvalidIdentity);
        }

        if (!ExternalLogin.IsValidIssuer(identity.Issuer) ||
            !ExternalLogin.IsValidSubject(identity.Subject))
        {
            return FederatedLoginResult.Refused(
                FederatedLoginOutcome.InvalidIdentity);
        }

        var now = time.GetUtcNow();

        // 1. Repeated identity: the existing link determines the account,
        // never the current e-mail address at the identity provider.
        // The account status is re-checked by the session store.
        var existing = await FindLinkAsync(
            identity.Issuer,
            identity.Subject,
            ct);

        if (existing is not null)
        {
            existing.RecordLogin(now);

            await db.SaveChangesAsync(ct);

            return await ExistingAsync(
                existing.AccountId,
                ct);
        }

        // 2. First login: only a verified e-mail may be used
        // to link an external identity to an existing account.
        if (!identity.EmailVerified ||
            string.IsNullOrWhiteSpace(identity.Email))
        {
            return FederatedLoginResult.Refused(
                FederatedLoginOutcome.EmailNotVerified);
        }

        var email =
            CredentialVerifier.NormalizeEmail(identity.Email);

        if (email.Length > CredentialVerifier.MaxEmailLength)
        {
            return FederatedLoginResult.Refused(
                FederatedLoginOutcome.NoMatchingAccount);
        }

        // IDN-03: the account status check and link insertion must
        // be protected by the same transaction.
        //
        // FOR SHARE prevents a concurrent account status update
        // until the transaction is committed or disposed.
        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var account = await db.Accounts
            .FromSqlInterpolated($"""
                SELECT *
                FROM identity.accounts
                WHERE email = {email}
                FOR SHARE
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);

        if (account is null)
        {
            return FederatedLoginResult.Refused(
                FederatedLoginOutcome.NoMatchingAccount);
        }

        // A blocked or archived account must not receive a new link.
        // The row lock keeps this status stable until the link
        // insertion transaction completes.
        if (account.Status != AccountStatus.Active)
        {
            return FederatedLoginResult.Refused(
                FederatedLoginOutcome.AccountInactive);
        }

        var linkedSubject = await db.ExternalLogins
            .AsNoTracking()
            .Where(login =>
                login.AccountId == account.Id &&
                login.Issuer == identity.Issuer)
            .Select(login => login.Subject)
            .SingleOrDefaultAsync(ct);

        if (linkedSubject is not null)
        {
            // Another request may have linked this identity
            // after the initial lookup.
            return linkedSubject == identity.Subject
                ? FederatedLoginResult.Existing(
                    account.Id,
                    account.Role)
                : FederatedLoginResult.Refused(
                    FederatedLoginOutcome.AccountAlreadyLinked);
        }

        // A verified e-mail alone is not enough for a privileged account:
        // otherwise whoever controls that e-mail at the provider could take
        // over a Teacher or Administrator account. The role comes from the
        // locked account row. Returning here disposes the transaction
        // (rollback), so nothing is stored and the row lock is released.
        if (!approval.AllowsFirstLink(
                account.Id,
                account.Role,
                identity.Issuer,
                identity.Subject))
        {
            return FederatedLoginResult.Refused(
                FederatedLoginOutcome.PrivilegedLinkRequiresApproval);
        }

        // 3. Insert: database constraints remain the final authority
        // on external identity uniqueness.
        var link = ExternalLogin.TryCreate(
            account.Id,
            identity.Issuer,
            identity.Subject,
            now);

        if (link is null)
        {
            return FederatedLoginResult.Refused(
                FederatedLoginOutcome.InvalidIdentity);
        }

        db.ExternalLogins.Add(link);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // EF Core uses a savepoint when saving changes inside
            // an existing transaction.
            //
            // Detach only the failed insert. Unrelated tracked
            // entities must remain untouched.
            db.Entry(link).State = EntityState.Detached;

            // If another request linked this same external identity,
            // its stored account determines the result.
            var winner = await FindLinkAsync(
                identity.Issuer,
                identity.Subject,
                ct);

            return winner is not null
                ? await ExistingAsync(
                    winner.AccountId,
                    ct)
                : FederatedLoginResult.Refused(
                    FederatedLoginOutcome.AccountAlreadyLinked);
        }

        // A newly created link is reported only after the
        // transaction has been successfully committed.
        await transaction.CommitAsync(ct);

        return FederatedLoginResult.New(
            account.Id,
            account.Role);
    }

    /// <summary>
    /// Resolves an already linked account without assuming that
    /// the referenced account must always be available.
    /// The session store performs the final account status check.
    /// </summary>
    private async Task<FederatedLoginResult> ExistingAsync(
        Guid accountId,
        CancellationToken ct)
    {
        var role = await db.Accounts
            .AsNoTracking()
            .Where(account => account.Id == accountId)
            .Select(account => (AccountRole?)account.Role)
            .SingleOrDefaultAsync(ct);

        return role is { } known
            ? FederatedLoginResult.Existing(
                accountId,
                known)
            : FederatedLoginResult.Refused(
                FederatedLoginOutcome.NoMatchingAccount);
    }

    private Task<ExternalLogin?> FindLinkAsync(
        string issuer,
        string subject,
        CancellationToken ct) =>
        db.ExternalLogins.SingleOrDefaultAsync(
            login =>
                login.Issuer == issuer &&
                login.Subject == subject,
            ct);

    /// <summary>
    /// Only federation-specific uniqueness conflicts are handled
    /// as expected identity linking outcomes.
    /// Other database failures propagate to FederatedLoginService.
    /// </summary>
    private static bool IsUniqueViolation(
        DbUpdateException ex) =>
        ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName:
                IssuerSubjectIndex or AccountIssuerIndex
        };
}