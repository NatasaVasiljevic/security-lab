using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Helpers.Accounts;
using Platform.Identity.Interfaces;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Accounts;

namespace Platform.Identity.Services.Accounts;

/// <summary>
/// IDN-01 / ADM-01 / AUD-01: an administrator creates an account in <c>identity.accounts</c>.
/// A created account and its <c>account.created</c> Audit record are one transaction: without the record nothing is
/// stored. A refusal (invalid input, e-mail taken) changes nothing and is recorded as a Failure.
/// The e-mail, the password and its hash never reach the Audit record or a log (AUD-03).
/// </summary>
public sealed partial class AccountRegistrationService(
    IPasswordPolicy passwordPolicy,
    IPasswordHasher hasher,
    IAccountRegistrationStore store,
    ITransactionalAuditWriter audit,
    ICorrelationContext correlation,
    ILogger<AccountRegistrationService> logger) : IAccountRegistration
{
    public async ValueTask<RegisterAccountResult> RegisterAsync(
        RegisterAccountCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The endpoint always passes the administrator that Access allowed. Without one there is no Audit actor,
        // and an account must never be created without its record.
        if (command.AdministratorId == Guid.Empty)
        {
            logger.LogError("Account creation refused: no administrator id was given.");
            return RegisterAccountResult.Unavailable();
        }

        var actor = new AuditContext(AuditActor.ForUser(command.AdministratorId), ResolveCorrelationId());

        var email = AccountEmail.Normalize(command.Email);
        if (!AccountEmail.IsValid(email))
            return await RefuseAsync(
                RegisterAccountResult.Invalid("Email adresa nije validna."), "invalid_email", actor, cancellationToken);

        var passwordErrors = passwordPolicy.Check(command.Password);
        if (passwordErrors.Count > 0)
            return await RefuseAsync(
                RegisterAccountResult.Invalid([.. passwordErrors]), "weak_password", actor, cancellationToken);

        // BCrypt is slow on purpose: hash before the transaction, so no database transaction waits for it.
        var account = new UserAccount(Guid.NewGuid(), email, AccountStatus.Active, AccountRole.Student);
        account.SetPasswordHash(hasher.Hash(command.Password));

        try
        {
            await using var work = await store.BeginAsync(cancellationToken);

            if (!await work.EmailExistsAsync(email, cancellationToken))
            {
                await work.AddAsync(account, cancellationToken);

                var recorded = await audit.WriteAsync(CreatedDraft(account.Id), actor, work.Transaction, cancellationToken);

                // No Audit record, no account: leaving the scope without a commit rolls the insert back.
                if (!recorded.IsRecorded)
                {
                    logger.LogError("Account creation was rolled back: Audit write ended as {Status}.", recorded.Status);
                    return RegisterAccountResult.Unavailable();
                }

                await work.CommitAsync(cancellationToken);
                return RegisterAccountResult.Created(account.Id);
            }
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Race: a concurrent registration stored the same e-mail after the check above. The unique index
            // ux_accounts_email decided, so this one is answered as "taken" below.
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            logger.LogError(ex, "Account creation was rolled back: the database failed.");
            return RegisterAccountResult.Unavailable();
        }

        return await RefuseAsync(RegisterAccountResult.Taken(), "identifier_taken", actor, cancellationToken);
    }

    /// <summary>
    /// Records a refusal in its own short transaction. A refusal changes nothing, so a failed Audit write is logged
    /// but does not change the answer (same rule as IDN-03).
    /// </summary>
    private async ValueTask<RegisterAccountResult> RefuseAsync(
        RegisterAccountResult result, string reasonCode, AuditContext actor, CancellationToken ct)
    {
        try
        {
            await using var work = await store.BeginAsync(ct);
            var recorded = await audit.WriteAsync(RefusedDraft(reasonCode), actor, work.Transaction, ct);

            if (recorded.IsRecorded)
                await work.CommitAsync(ct);
            else
                logger.LogError("A refused account creation ({ReasonCode}) was not recorded: {Status}.", reasonCode, recorded.Status);
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            logger.LogError(ex, "A refused account creation ({ReasonCode}) was not recorded.", reasonCode);
        }

        return result;
    }

    private static AuditEventDraft CreatedDraft(Guid accountId) =>
        new(
            AuditEventTypes.AccountCreated,
            AuditOutcome.Success,
            Resource: new AuditResourceRef(AuditResourceTypes.Account, accountId.ToString("D")));

    // No resource: a refused creation has no account. The reason is a stable code, never the typed e-mail.
    private static AuditEventDraft RefusedDraft(string reasonCode) =>
        new(
            AuditEventTypes.AccountCreated,
            AuditOutcome.Failure,
            Details: new Dictionary<string, string>(StringComparer.Ordinal) { ["reasonCode"] = reasonCode });

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private string ResolveCorrelationId() =>
        correlation.CorrelationId is { } id && CorrelationIdPattern().IsMatch(id)
            ? id
            : Guid.NewGuid().ToString("N");

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex CorrelationIdPattern();
}