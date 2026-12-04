using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Interfaces.Access;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Access;
using Platform.Identity.Services.Federation;
using Platform.Identity.Composition;

namespace Platform.Identity.Tests.Composition;

[TestFixture]
public class IdentityModuleTests
{
    private ServiceProvider _provider = null!;
    private IServiceScope _scope = null!;
    private PlatformIdentityDbContext _context = null!;

    [SetUp]
    public void SetUp()
    {
        _provider = BuildProvider("Host=localhost;Database=model_only");
        _scope = _provider.CreateScope();
        _context = _scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
    }

    [TearDown]
    public void TearDown()
    {
        _context.Dispose();
        _scope.Dispose();
        _provider.Dispose();
    }

    [Test]
    public void Module_ResolvesContext_WithoutConnectionString()
    {
        using var provider = BuildProvider(connectionString: null);
        using var scope = provider.CreateScope();

        Assert.That(scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>(), Is.Not.Null);
    }

    [Test]
    public void Module_ResolvesSessionStore()
    {
        Assert.That(_scope.ServiceProvider.GetRequiredService<ISessionStore>(), Is.Not.Null);
    }

    [Test]
    public void Module_ResolvesFederatedLoginService()
    {
        var service = _scope.ServiceProvider.GetRequiredService<IFederatedLoginService>();

        Assert.That(service, Is.TypeOf<FederatedLoginService>());
    }

    [Test]
    public void Module_FederatedLoginService_IsScoped()
    {
        var first = _scope.ServiceProvider.GetRequiredService<IFederatedLoginService>();

        var second = _scope.ServiceProvider.GetRequiredService<IFederatedLoginService>();

        using var anotherScope = _provider.CreateScope();

        var third = anotherScope.ServiceProvider.GetRequiredService<IFederatedLoginService>();

        Assert.That(second, Is.SameAs(first));
        Assert.That(third, Is.Not.SameAs(first));
    }

    [Test]
    public void Module_ResolvesSessionManager_WithAuditDependencies()
    {
        Assert.That(_scope.ServiceProvider.GetRequiredService<ISessionManager>(), Is.Not.Null);
    }

    [Test]
    public void Accounts_AreMappedToIdentitySchema()
    {
        var account = AccountEntity();

        Assert.That(account.GetSchema(), Is.EqualTo("identity"));
        Assert.That(account.GetTableName(), Is.EqualTo("accounts"));
    }

    [Test]
    public void Email_HasUniqueIndex()
    {
        var index = AccountEntity().GetIndexes()
            .Single(i => i.Properties.Single().Name == nameof(UserAccount.Email));

        Assert.That(index.IsUnique, Is.True);
    }

    [Test]
    public void Status_IsStoredAsText()
    {
        var status = AccountEntity().FindProperty(nameof(UserAccount.Status))!;

        Assert.That(status.GetProviderClrType(), Is.EqualTo(typeof(string)));
    }

    [Test]
    public void Role_IsStoredAsString_InAccountsTable()
    {
        var role = AccountEntity().FindProperty(nameof(UserAccount.Role))!;

        Assert.That(role.GetColumnName(), Is.EqualTo("role"));
        Assert.That(role.GetProviderClrType(), Is.EqualTo(typeof(string)));
        Assert.That(role.IsNullable, Is.False);
    }

    [Test]
    public void PasswordHash_IsOptionalColumn()
    {
        var hash = AccountEntity().FindProperty(nameof(UserAccount.PasswordHash))!;

        Assert.That(hash.GetColumnName(), Is.EqualTo("password_hash"));
        Assert.That(hash.IsNullable, Is.True);
    }

    [Test]
    public void Migrations_MatchTheModel()
    {
        Assert.That(_context.Database.HasPendingModelChanges(), Is.False);
    }

    // IDN-06: the MFA purpose is reachable only through ITotpSecretProtector, never through a plain IDataProtector.
    [Test]
    public void Module_RegistersNoPlainDataProtector_OnlyTheTotpSecretProtector()
    {
        Assert.That(_provider.GetService<IDataProtector>(), Is.Null);
        Assert.That(_provider.GetRequiredService<ITotpSecretProtector>(), Is.Not.Null);
    }

    [Test]
    public void TotpSecretProtector_CannotBeReadWithAnotherPurpose_AndCannotReadOtherPurposes()
    {
        var totp = _provider.GetRequiredService<ITotpSecretProtector>();
        var other = _provider.GetRequiredService<IDataProtectionProvider>().CreateProtector("SomeOtherModule");

        var secretCiphertext = totp.Protect("JBSWY3DPEHPK3PXP");
        var otherCiphertext = other.Protect("other module data");

        Assert.That(totp.Unprotect(secretCiphertext), Is.EqualTo("JBSWY3DPEHPK3PXP"));
        Assert.Throws<CryptographicException>(() => other.Unprotect(secretCiphertext));
        Assert.Throws<CryptographicException>(() => totp.Unprotect(otherCiphertext));
    }

    // ACC-05: the base IRequestSubjectResolver is chosen in the module by the host environment.
    [TestCase("Production", typeof(UnauthenticatedSubjectResolver))]
    [TestCase("Staging", typeof(UnauthenticatedSubjectResolver))]
    [TestCase("Development", typeof(DevelopmentSubjectResolver))]
    public void Module_RegistersSubjectResolver_ForTheEnvironment(string environment, Type expected)
    {
        using var provider = BuildProviderWithEnvironment(environment);

        Assert.That(provider.GetRequiredService<IRequestSubjectResolver>(), Is.TypeOf(expected));
    }

    // Identity:DevSubjectId must never make a caller known outside Development.
    [Test]
    public void SubjectResolver_InProduction_IgnoresDevSubjectId()
    {
        using var provider = BuildProviderWithEnvironment(Environments.Production,
            new Dictionary<string, string?> { ["Identity:DevSubjectId"] = "dev-user" });

        var subject = provider.GetRequiredService<IRequestSubjectResolver>().Resolve(new DefaultHttpContext());

        Assert.That(subject, Is.Null);
    }

    [Test]
    public void SubjectResolver_InDevelopment_UsesDevSubjectId()
    {
        using var provider = BuildProviderWithEnvironment(Environments.Development,
            new Dictionary<string, string?> { ["Identity:DevSubjectId"] = "dev-user" });

        var subject = provider.GetRequiredService<IRequestSubjectResolver>().Resolve(new DefaultHttpContext());

        Assert.That(subject?.Id, Is.EqualTo("dev-user"));
    }

    // The choice is made when the resolver is first resolved, so a container without IHostEnvironment must fail
    // loudly instead of silently falling back to one of the two resolvers.
    [Test]
    public void SubjectResolver_WithoutHostEnvironment_Throws()
    {
        using var provider = BuildProviderWithoutEnvironment();
        
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IRequestSubjectResolver>());
    }

    // US-22: persistence and encryption of the key ring are tested in MfaKeyRingTests.

    private IEntityType AccountEntity() => _context.Model.FindEntityType(typeof(UserAccount))!;

    private static ServiceProvider BuildProvider(string? connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"ConnectionStrings:{IdentityModule.ConnectionStringName}"] = connectionString
            })
            .Build();

        return new ServiceCollection()
            .AddLogging()
            .AddSingleton(Mock.Of<IHostEnvironment>(environment =>
                environment.EnvironmentName == Environments.Development))
            .AddSingleton(Mock.Of<ITrustedAuditWriter>())
            .AddSingleton(Mock.Of<ITransactionalAuditWriter>())
            .AddSingleton(Mock.Of<ICorrelationContext>())
            .AddIdentityModule(configuration)
            .BuildServiceProvider();
    }

    // Like BuildProvider, but with no IHostEnvironment at all: the resolver factory must then throw instead of
    // silently choosing one of the two resolvers.
    private static ServiceProvider BuildProviderWithoutEnvironment()
    {
        var configuration = new ConfigurationBuilder().Build();

        return new ServiceCollection()
            .AddLogging()
            .AddSingleton(Mock.Of<ITrustedAuditWriter>())
            .AddSingleton(Mock.Of<ITransactionalAuditWriter>())
            .AddSingleton(Mock.Of<ICorrelationContext>())
            .AddIdentityModule(configuration)
            .BuildServiceProvider();
    }

    // The environment is added AFTER the module on purpose: AddMfaKeyRing reads IHostEnvironment only if it is already
    // registered, and outside Development it then demands a certificate and KeysPath. These tests are about the
    // resolver, so the key ring stays out; the resolver factory reads the environment lazily from the provider.
    private static ServiceProvider BuildProviderWithEnvironment(
        string environment,
        Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings ?? new Dictionary<string, string?>())
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<ITrustedAuditWriter>());
        services.AddSingleton(Mock.Of<ITransactionalAuditWriter>());
        services.AddSingleton(Mock.Of<ICorrelationContext>());
        services.AddSingleton<IConfiguration>(configuration);
        services.AddIdentityModule(configuration);
        services.AddSingleton(Mock.Of<IHostEnvironment>(host => host.EnvironmentName == environment));
        return services.BuildServiceProvider();
    }
}