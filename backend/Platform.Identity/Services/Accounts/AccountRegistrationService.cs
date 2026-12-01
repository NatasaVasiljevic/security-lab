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
/// IDN-01 / ADM-01 / AUD-01: an administrator creates an account in
/// <c>identity.accounts</c>.
/// A created account and its <c>account.created</c> Audit record
/// are persisted within the same transaction.
/// A refusal changes no account data and is recorded as a Failure
/// when Audit infrastructure is available.
/// The e-mail, password and password hash are not included
/// in application Audit records or service logs (AUD-03).
/// </summary>
public sealed partial class AccountRegistrationService(
    IPasswordPolicy passwordPolicy,
    IPasswordHasher hasher,
    IAccountRegistrationStore store,
    ITransactionalAuditWriter audit,
    ICorrelationContext correlation,
    ILogger<AccountRegistrationService> logger) : IAccountRegistration
{
    private const string EmailUniqueConstraint =
        "ux_accounts_email";

    public async ValueTask<RegisterAccountResult> RegisterAsync(
        RegisterAccountCommand command,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The endpoint passes the administrator allowed by Access.
        // An account must never be created without an Audit actor.
        if (command.AdministratorId == Guid.Empty)
        {
            logger.LogError(
                "Account creation refused: no administrator id was given.");

            return RegisterAccountResult.Unavailable();
        }

        var actor = new AuditContext(
            AuditActor.ForUser(command.AdministratorId),
            ResolveCorrelationId());

        var email = AccountEmail.Normalize(command.Email);

        if (!AccountEmail.IsValid(email))
        {
            return await RefuseAsync(
                RegisterAccountResult.Invalid(
                    "Email adresa nije validna."),
                "invalid_email",
                actor,
                cancellationToken);
        }

        var passwordErrors =
            passwordPolicy.Check(command.Password);

        if (passwordErrors.Count > 0)
        {
            return await RefuseAsync(
                RegisterAccountResult.Invalid([.. passwordErrors]),
                "weak_password",
                actor,
                cancellationToken);
        }

        // Hash before opening the transaction so that the database
        // transaction does not wait for BCrypt.
        var account = new UserAccount(
            Guid.NewGuid(),
            email,
            AccountStatus.Active,
            AccountRole.Student);

        account.SetPasswordHash(
            hasher.Hash(command.Password));

        try
        {
            await using var work =
                await store.BeginAsync(cancellationToken);

            if (!await work.EmailExistsAsync(
                    email,
                    cancellationToken))
            {
                await work.AddAsync(
                    account,
                    cancellationToken);

                var recorded = await audit.WriteAsync(
                    CreatedDraft(account.Id),
                    actor,
                    work.Transaction,
                    cancellationToken);

                // Without a recorded Audit event, the transaction
                // must not be committed.
                if (!recorded.IsRecorded)
                {
                    logger.LogError(
                        "Account creation was not committed: "
                        + "Audit write ended as {Status}. "
                        + "Correlation: {CorrelationId}",
                        recorded.Status,
                        actor.CorrelationId);

                    return RegisterAccountResult.Unavailable();
                }

                await work.CommitAsync(cancellationToken);

                return RegisterAccountResult.Created(account.Id);
            }
        }
        catch (DbUpdateException ex)
            when (IsEmailUniqueViolation(ex))
        {
            // A concurrent registration inserted the same email.
            // The email unique index is the final authority.
        }
        catch (Exception ex)
            when (IsDatabaseFailure(ex))
        {
            // A connection failure during commit can leave the
            // transaction outcome unknown. Do not claim rollback.
            LogDatabaseFailure(
                "account_creation",
                ex,
                actor.CorrelationId);

            return RegisterAccountResult.Unavailable();
        }

        return await RefuseAsync(
            RegisterAccountResult.Taken(),
            "identifier_taken",
            actor,
            cancellationToken);
    }

    /// <summary>
    /// Records a refusal in a separate short transaction.
    /// A refusal changes no account data, so an unavailable Audit
    /// infrastructure does not change the original refusal result.
    /// </summary>
    private async ValueTask<RegisterAccountResult> RefuseAsync(
        RegisterAccountResult result,
        string reasonCode,
        AuditContext actor,
        CancellationToken ct)
    {
        try
        {
            await using var work =
                await store.BeginAsync(ct);

            var recorded = await audit.WriteAsync(
                RefusedDraft(reasonCode),
                actor,
                work.Transaction,
                ct);

            if (recorded.IsRecorded)
            {
                await work.CommitAsync(ct);
            }
            else
            {
                logger.LogError(
                    "A refused account creation ({ReasonCode}) "
                    + "was not recorded: {Status}. "
                    + "Correlation: {CorrelationId}",
                    reasonCode,
                    recorded.Status,
                    actor.CorrelationId);
            }
        }
        catch (Exception ex)
            when (IsDatabaseFailure(ex))
        {
            logger.LogError(
                "A refused account creation ({ReasonCode}) "
                + "could not be confirmed as recorded. "
                + "Failure type: {FailureType}; "
                + "correlation: {CorrelationId}",
                reasonCode,
                ex.GetType().Name,
                actor.CorrelationId);
        }

        return result;
    }

    private static AuditEventDraft CreatedDraft(Guid accountId) =>
        new(
            AuditEventTypes.AccountCreated,
            AuditOutcome.Success,
            Resource: new AuditResourceRef(
                AuditResourceTypes.Account,
                accountId.ToString("D")));

    // A refused creation has no newly created account resource.
    // The reason is a stable code, never the supplied email.
    private static AuditEventDraft RefusedDraft(string reasonCode) =>
        new(
            AuditEventTypes.AccountCreated,
            AuditOutcome.Failure,
            Details: new Dictionary<string, string>(
                StringComparer.Ordinal)
            {
                ["reasonCode"] = reasonCode
            });

    /// <summary>
    /// Only a violation of the account email unique index
    /// represents an identifier conflict.
    /// </summary>
    private static bool IsEmailUniqueViolation(
        DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: EmailUniqueConstraint
        };

    /// <summary>
    /// Recognizes direct and wrapped database failures.
    /// Unrelated programming errors and cancellation
    /// are not converted into ordinary business results.
    /// </summary>
    private static bool IsDatabaseFailure(Exception exception) =>
        exception is DbException
            or DbUpdateException
            or InvalidOperationException
            {
                InnerException: DbException or DbUpdateException
            };

    /// <summary>
    /// Logs infrastructure failures without exception messages,
    /// database parameters or sensitive account information.
    /// </summary>
    private void LogDatabaseFailure(
        string operation,
        Exception exception,
        string correlationId)
    {
        logger.LogError(
            "Account registration database operation failed. "
            + "Operation: {Operation}; "
            + "failure type: {FailureType}; "
            + "correlation: {CorrelationId}",
            operation,
            exception.GetType().Name,
            correlationId);
    }

    private string ResolveCorrelationId() =>
        correlation.CorrelationId is { } id &&
        CorrelationIdPattern().IsMatch(id)
            ? id
            : Guid.NewGuid().ToString("N");

    [GeneratedRegex(
        "^[A-Za-z0-9._-]{1,64}$",
        RegexOptions.CultureInvariant)]
    private static partial Regex CorrelationIdPattern();
}