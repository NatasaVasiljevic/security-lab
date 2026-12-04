using Platform.Access.Contracts;
using Platform.Membership.Infrastructure.AccessControl;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Infrastructure;
using Platform.Membership.Infrastructure.Accounts;
using Platform.Membership.Infrastructure.Courses;
using Platform.Membership.Infrastructure.Delegations;
using Platform.Membership.Infrastructure.Persistence;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
namespace Platform.Membership.Composition;
using Platform.Membership.Application;

public static class MembershipServiceCollectionExtensions
{
    /// <summary>
    /// Uključuje modul za članstvo u kursu (ACC-02). Poziva ga AddMembership() iz Platform.Api,
    /// pre AddAccessControl().
    /// </summary>
    public static IServiceCollection AddMembershipModule(
    this IServiceCollection services,
    IHostEnvironment environment)
    {
        // #323: null okruzenje se ne odbija izuzetkom, nego se tretira kao produkcija (fail-closed):
        // nema probnih kurseva, a Access cita clanstvo iz baze.
        var isDevelopment = environment?.IsDevelopment() == true;
        // Fabrika umesto direktnog DbContext-a: politike pristupa su singleton,
        // pa svaka operacija otvara kratak, sopstveni kontekst.
        services.AddDbContextFactory<MembershipDbContext>((sp, options) =>
        options.UseNpgsql(
        sp.GetRequiredService<IConfiguration>().GetConnectionString(MembershipConnection.Name),
        npgsql => npgsql.MigrationsHistoryTable(
        "__EFMigrationsHistory", MembershipDbContext.Schema)));
        services.TryAddSingleton(TimeProvider.System);
        // AUD-01: audit zapis o upisu ide u istu transakciju kao upis (javni ugovor Tima 12).
        services.TryAddSingleton<ITransactionalAuditWriter, PostgresTransactionalAuditWriter>();
        services.AddSingleton<IMembershipStore, EfMembershipStore>();
        // ACC-07-2: skladište delegacija.
        services.AddSingleton<IDelegationStore, EfDelegationStore>();
        // ACC-07-8: audit zapis kada delegacija sama istekne (na 5 minuta, Service akter).
        services.AddHostedService<DelegationExpiryRecorder>();

        // Platform.Api registruje pravi adapter nad nalozima; dok ga nema, ništa ne prolazi.
        services.TryAddSingleton<IAccountStatusReader, UnavailableAccountStatusReader>();
        if (isDevelopment)
        {
            services.AddSingleton<ICourseReader, DevelopmentCourseReader>();
        }
        else
        {
            services.AddSingleton<ICourseReader, UnavailableCourseReader>();
        }

        services.AddScoped<IMembershipService, MembershipService>();

        // ACC-07-4: servis za dodelu delegacija.
        services.AddScoped<GrantDelegationService>();
        services.AddScoped<RevokeDelegationService>();
        services.AddScoped<ListDelegationsService>();

        // Ranije (u svim okruzenjima):
        // services.AddSingleton<IMembershipReader, StoreMembershipReader>();
        //
        // Provera pristupa cita clanstvo iz nase baze samo van Development-a.
        // U Development-u ostaju lokalni demo citaci drugih modula (npr. laboratorije), kao na main-u,
        // dok se timovi ne dogovore oko zajednickih probnih podataka. Bez ijednog citaca Access odbija (ACC-05).
        if (!isDevelopment)
        {
            services.AddSingleton<IMembershipReader, StoreMembershipReader>();
        }

        return services;
    }
}