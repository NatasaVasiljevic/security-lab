using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Platform.Access.Middleware;
using Platform.Identity.Entities;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Services.PasswordReset;
using Platform.Identity.Interfaces.Access;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.Failures;
using Platform.Identity.Interfaces.Login;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Options.Login;
using Platform.Identity.Options.Mfa;
using Platform.Identity.Options.Federation;
using Platform.Identity.Options.Sessions;
using Platform.Identity.Persistence;
using Platform.Identity.Persistence.Credentials;
using Platform.Identity.Persistence.Failures;
using Platform.Identity.Persistence.Accounts;
using Platform.Identity.Persistence.Mfa;
using Platform.Identity.Persistence.Sessions;
using Platform.Identity.Services.Access;
using Platform.Identity.Services.Audit;
using Platform.Identity.Services.Accounts;
using Platform.Identity.Services.Credentials;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Login;
using Platform.Identity.Services.Mfa;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Persistence.Federation;
using Platform.Identity.Services.Federation;
using Platform.Identity.Options.PasswordReset;
using Platform.Identity.Persistence.PasswordReset;
using Platform.Identity.Interfaces;
using Platform.Identity.Services;

namespace Platform.Identity.Composition;

/// <summary>
/// Single entry point for Program.cs: builder.Services.AddIdentityModule(builder.Configuration).
/// Registers everything Identity owns, including the ASP.NET Identity store that IDN-04 still uses (#261).
/// </summary>
public static class IdentityModule
{
    public const string ConnectionStringName = "Identity";

    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);

        services.AddDbContext<PlatformIdentityDbContext>(options => options.UseIdentityNpgsql(connectionString));

        // IDN-04: password change still uses ASP.NET Identity over identity.AspNetUsers (AccountDbContext).
        // Merged here from IdentityServiceCollectionExtensions (#261), so Program.cs calls one AddIdentityModule.
        services.AddDbContext<AccountDbContext>(options => options.UseIdentityNpgsql(connectionString));
        services.AddIdentityCore<AppUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 12;
            })
            .AddEntityFrameworkStores<AccountDbContext>();

        services.AddDataProtection().SetApplicationName(MfaKeyRingRegistration.ApplicationName);
        // US-22: where the keys are kept and how they are encrypted at rest is set only here; outside Development the
        // host does not start without a protected key ring.
        services.AddMfaKeyRing(configuration);
        // IDN-06: no plain IDataProtector is registered; only MFA gets the MFA purpose.
        services.AddSingleton<ITotpSecretProtector, DataProtectionTotpSecretProtector>();

        // IDN-05: an invalid lockout setting stops the service from starting.
        services.AddOptions<IdentityLockoutOptions>()
            .Bind(configuration.GetSection(IdentityLockoutOptions.Section))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<IdentityLockoutOptions>, IdentityLockoutOptionsValidator>();

        // US-18: the MFA lockout has its own section and stricter limits; an invalid value stops the start.
        services.AddOptions<MfaLockoutOptions>()
            .Bind(configuration.GetSection(MfaLockoutOptions.Section))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<MfaLockoutOptions>, MfaLockoutOptionsValidator>();

        // US-14: session lifetime and inactivity timeouts; an invalid combination stops the start.
        services.AddOptions<SessionOptions>()
            .Bind(configuration.GetSection(SessionOptions.Section))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<SessionOptions>, SessionOptionsValidator>();

        // US-19: roles that must use MFA; an unknown role name stops the start.
        services.AddOptions<MfaPolicyOptions>()
            .Bind(configuration.GetSection(MfaPolicyOptions.Section))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<MfaPolicyOptions>>(provider =>
            new MfaPolicyOptionsValidator(provider.GetRequiredService<IHostEnvironment>(), configuration));
        services.AddSingleton<IMfaPolicy, RoleMfaPolicy>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IPasswordHasher, BCryptPasswordHasher>();
        services.TryAddSingleton<IResetTokenGenerator, ResetTokenGenerator>();
        services.TryAddSingleton<IBackupCodeGenerator, BackupCodeGenerator>();
        services.AddOptions<PasswordResetLinkOptions>().Bind(configuration.GetSection(PasswordResetLinkOptions.Section));
        services.TryAddScoped<IPasswordResetRecipientReader, EfPasswordResetRecipientReader>();
        services.TryAddScoped<IPasswordResetMailTransport, SmtpPasswordResetMailTransport>();
        services.TryAddScoped<IPasswordResetLinkSender, SmtpPasswordResetLinkSender>();
        services.TryAddScoped<IPasswordResetTokenStore, EfPasswordResetTokenStore>();
        services.TryAddScoped<IPasswordResetTokenIssuer, PasswordResetTokenIssuer>();
        services.TryAddScoped<IPasswordResetAccountReader, EfPasswordResetAccountReader>();
        services.TryAddSingleton<IPasswordResetRequestQueue, PasswordResetRequestQueue>();
        services.TryAddScoped<IPasswordResetRequestService, PasswordResetRequestService>();
        services.AddHostedService<PasswordResetRequestWorker>();
        services.TryAddScoped<IPasswordResetCompletionStore, EfPasswordResetCompletionStore>();
        services.TryAddScoped<IPasswordResetCompletionService, PasswordResetCompletionService>();
        services.TryAddScoped<IPasswordChangeStore, EfPasswordChangeStore>();
        services.TryAddScoped<IPasswordChangeService, PasswordChangeService>();
        services.AddScoped<ICredentialStore, EfCredentialStore>();
        services.AddScoped<IAccountStatusReader, EfAccountStatusReader>();
        services.AddScoped<IAccountEmailReader, EfAccountEmailReader>();
        services.AddScoped<ICredentialVerifier, CredentialVerifier>();
        services.AddScoped<IdentityAuditProducer>();
        services.AddScoped<ISessionStore, SessionStore>();
        services.AddScoped<IMfaCredentialsStore, EfMfaCredentialsStore>();
        services.AddScoped<IMfaService, MfaService>();
        // IDN-09: backup code generation and atomic single-use redemption.
        services.TryAddScoped<EfBackupCodeStore>();
        services.TryAddScoped<IBackupCodeStore>(provider => provider.GetRequiredService<EfBackupCodeStore>());
        services.TryAddScoped<IBackupCodeConsumption>(provider => provider.GetRequiredService<EfBackupCodeStore>());
        services.TryAddScoped<IBackupCodeGenerationService, BackupCodeGenerationService>();
        services.TryAddScoped<IAuthenticatedBackupCodeGenerationService, AuthenticatedBackupCodeGenerationService>();
        services.TryAddScoped<IBackupCodeRedemptionService, BackupCodeRedemptionService>();
        services.TryAddScoped<IBackupCodeMfaVerificationService, BackupCodeMfaVerificationService>();
        services.AddScoped<IExternalIdentityLinker, ExternalIdentityLinker>();
        // IDN-08: the first link of a non-Student account needs an identity approved in advance;
        // an invalid or ambiguous approved link stops the start.
        services.AddOptions<FederatedLinkApprovalOptions>()
            .Bind(configuration.GetSection(FederatedLinkApprovalOptions.Section))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<FederatedLinkApprovalOptions>, FederatedLinkApprovalOptionsValidator>();
        // The rule also reads Identity:AdminAccountIds (administrators are granted by that list, not by the role),
        // so it gets the same configuration the module was built with.
        services.AddSingleton<IFederatedLinkApproval>(provider => new ConfiguredFederatedLinkApproval(
            provider.GetRequiredService<IOptions<FederatedLinkApprovalOptions>>(),
            configuration));
        // IDN-01 / IDN-08: services recognize database failures without referencing EF Core or Npgsql.
        services.AddSingleton<IDatabaseFailureDetector, EfDatabaseFailureDetector>();

        // IDN-08: validated OIDC principal -> account -> MFA -> session and Audit.
        services.AddScoped<IFederatedLoginService, FederatedLoginService>();
        // IDN-01: the account and its account.created Audit record are one transaction in identity.accounts.
        services.AddSingleton<IPasswordPolicy, PasswordPolicy>();
        services.AddScoped<IAccountRegistrationStore, EfAccountRegistrationStore>();
        services.AddScoped<IAccountRegistration, AccountRegistrationService>();

        // IDN-03: the account status is written to identity.accounts (the same source login reads), in one transaction
        // with the session revocation and the Audit record.
        services.AddScoped<IAccountStatusStore, EfAccountStatusStore>();
        services.AddScoped<ChangeAccountStatus>();
        // IDN-05: administrator unlock (account.unlock, registered by REV-05), same store and transaction as IDN-03.
        services.AddScoped<UnlockAccount>();
        // IDN-03 / IDN-05: only an administrator (Stub:AdminIds) may change the status of an account or unlock it.
        services.AddSingleton<IAdminDirectory, ConfigAdminDirectory>();
        services.AddSingleton<IAccountAdministrationDecision, AdminOnlyAccountAdministrationDecision>();

        // US-15 / SEC-03: the CSRF request token is bound to the session cookie. AddAntiforgery in Program.cs only
        // adds its default provider when none is registered, so this one is used.
        services.AddSingleton<IAntiforgeryAdditionalDataProvider, CsrfSessionBinding>();

        // IDN-07: session issuing, review and revocation; the caller identity is resolved from the session.
        services.AddScoped<ISessionManager, SessionManager>();
        services.AddScoped<ISessionCreator, StoreSessionCreator>();
        services.AddScoped<IIdentityContext, SessionIdentityContext>();

        // IDN-05 / login, logout
        services.AddScoped<ILoginService, LoginService>();
        services.AddScoped<ILogoutService, LogoutService>();

        // ACC-05: who the caller is. In Development the subject may come from Identity:DevSubjectId; everywhere else
        // the base resolver knows no one, and the session decorators registered later in Program.cs supply the caller.
        services.AddSingleton<IRequestSubjectResolver>(provider =>
            provider.GetRequiredService<IHostEnvironment>().IsDevelopment()
                ? new DevelopmentSubjectResolver(provider.GetRequiredService<IConfiguration>())
                : new UnauthenticatedSubjectResolver());
        services.AddScoped<IAccessSubjectProvider, ResolverAccessSubjectProvider>();

        return services;
    }

    internal static DbContextOptionsBuilder UseIdentityNpgsql(this DbContextOptionsBuilder options, string? connectionString) =>
        options.UseNpgsql(connectionString, npgsql =>
            npgsql.MigrationsHistoryTable("__EFMigrationsHistory", PlatformIdentityDbContext.SchemaName));
}