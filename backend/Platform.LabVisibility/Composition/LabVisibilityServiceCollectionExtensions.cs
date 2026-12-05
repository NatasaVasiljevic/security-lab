using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Access.Composition;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Audit.Contracts;
using Platform.LabVisibility.Application.EvaluatorKeys;
using Platform.LabVisibility.Application.Preview;
using Platform.LabVisibility.Application.Publication;
using Platform.LabVisibility.Application.StudentView;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Infrastructure.Auditing;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.LabVisibility.Infrastructure.Policies;
using Platform.LabVisibility.Infrastructure.Publication;

namespace Platform.LabVisibility.Composition;

public static class LabVisibilityServiceCollectionExtensions
{
    // Bez host okruženja (unit testovi sa ServiceCollection) ostaje in-memory članstvo.
    public static bool UsesInMemoryMembership(IHostEnvironment? environment) =>
        environment is null
        || environment.IsDevelopment()
        || environment.IsEnvironment("Testing");

    public static IServiceCollection AddLabVisibility(
        this IServiceCollection services)
    {
        // PostgreSQL se koristi kada je podešena konekcija.
        // EF reader i store koriste fabriku DbContext-a.
        services.AddSingleton<InMemoryLabPublicContentReader>();
        services.AddSingleton<InMemoryEvaluatorKeyStore>();

        services.AddDbContextFactory<LabVisibilityDbContext>((sp, options) =>
            options.UseNpgsql(
                LabVisibilityDatabase.GetConnectionString(sp),
                LabVisibilityDesignTimeDbContextFactory.Configure));

        services.AddSingleton<EfLabPublicContentReader>();
        services.AddSingleton<EfEvaluatorKeyStore>();

        services.AddSingleton<ILabPublicContentReader>(sp =>
        {
            if (LabVisibilityDatabase.IsConfigured(sp))
            {
                return sp.GetRequiredService<EfLabPublicContentReader>();
            }

            return sp.GetRequiredService<InMemoryLabPublicContentReader>();
        });

        services.AddSingleton<IEvaluatorKeyStore>(sp =>
        {
            if (LabVisibilityDatabase.IsConfigured(sp))
            {
                return sp.GetRequiredService<EfEvaluatorKeyStore>();
            }

            return sp.GetRequiredService<InMemoryEvaluatorKeyStore>();
        });

        // Demo podaci idu u skladište koje je stvarno registrovano. Izbor implementacije je ovde,
        // u composition root-u, a seed zavisi samo od ILabVisibilityDemoSeeder (DIP). Testni host
        // (LabPreviewHostFactory) zamenjuje skladište sa InMemory i kada lokalni .env ima
        // ConnectionStrings:LabVisibility, pa se seeder bira po registrovanom skladištu.
        services.AddSingleton<InMemoryLabVisibilityDemoSeeder>();
        services.AddSingleton<EfLabVisibilityDemoSeeder>();
        services.AddSingleton<ILabVisibilityDemoSeeder>(sp =>
            sp.GetRequiredService<IEvaluatorKeyStore>() is EfEvaluatorKeyStore
                ? sp.GetRequiredService<EfLabVisibilityDemoSeeder>()
                : sp.GetRequiredService<InMemoryLabVisibilityDemoSeeder>());

        // Članstvo na kursu (#299): van Development-a i Testing-a jedini izvor je ACC-02,
        // kroz AccCourseMembership nad IMembershipReader. In-memory članstvo ostaje samo za lokalni
        // razvoj i testove: u Development-u laboratorije prave IMembershipReader nad ovim ugovorom
        // (DevelopmentLaboratoryMembershipReader), pa bi adapter tamo napravio krug.
        services.AddSingleton<InMemoryCourseMembership>();
        services.AddSingleton<AccCourseMembership>();
        services.AddSingleton<ICourseMembership>(sp =>
            UsesInMemoryMembership(sp.GetService<IHostEnvironment>())
                ? sp.GetRequiredService<InMemoryCourseMembership>()
                : sp.GetRequiredService<AccCourseMembership>());

        services.AddLogging();
        // KT2 (kartica 2): trajni audit kroz AUD modul kada ga host registruje (AddAudit),
        // inače zapis u log (testovi i alati bez AUD modula).
        services.AddSingleton<LoggerLabVisibilityAudit>();
        services.AddSingleton<AuditWriterLabVisibilityAudit>();
        services.AddSingleton<ILabVisibilityAudit>(sp =>
            sp.GetRequiredService<IServiceProviderIsService>().IsService(typeof(ITrustedAuditWriter))
                ? sp.GetRequiredService<AuditWriterLabVisibilityAudit>()
                : sp.GetRequiredService<LoggerLabVisibilityAudit>());
        services.AddSingleton<EvaluatorKeyReader>();

        services.AddScoped<GetStudentLabView>();
        services.AddScoped<IGetStudentLabView>(sp => sp.GetRequiredService<GetStudentLabView>());

        // AUT-07: pregled pre objave (Cvetojević)
        services.AddScoped<PreviewStudentView>();
        services.AddScoped<IPreviewStudentView>(sp => sp.GetRequiredService<PreviewStudentView>());

        // KT2 ugovori (docs/contracts/LabVisibility-KT2.md):
        // upis ključa (Gajić, kartica 5) i stanje objave od AUT-01/REV (stub do njihovog adaptera).
        services.AddScoped<ISaveEvaluatorKey, SaveEvaluatorKey>();
        services.AddSingleton<StubLabPublicationSource>();
        services.AddSingleton<ILabPublicationSource>(
            sp => sp.GetRequiredService<StubLabPublicationSource>());

        // AUT-07 (KT2): objava i arhiviranje menjaju šta student vidi (Cvetojević).
        services.AddSingleton<EfLabPublicationStateStore>();
        services.AddSingleton<EfEvaluatorKeyCoverage>();
        services.AddSingleton<ILabPublicationStateStore>(sp =>
            LabVisibilityDatabase.IsConfigured(sp)
                ? sp.GetRequiredService<EfLabPublicationStateStore>()
                : sp.GetRequiredService<InMemoryLabPublicContentReader>());
        services.AddSingleton<IEvaluatorKeyCoverage>(sp =>
            LabVisibilityDatabase.IsConfigured(sp)
                ? sp.GetRequiredService<EfEvaluatorKeyCoverage>()
                : sp.GetRequiredService<InMemoryEvaluatorKeyStore>());
        services.AddScoped<ApplyLabPublication>();

        return services;
    }

    // #185 (strogi ACC-05): katalog i politike se zamrzavaju u AddAccessControl(), pa se LabVisibility
    // radnje prijavljuju pre toga. Istu metodu koriste Program.cs i testovi (kao AddRevisionAccessPolicies, #192).
    public static IServiceCollection AddLabVisibilityAccess(
        this IServiceCollection services)
    {
        // Ulazna radnja na HTTP rutama /student-view i /preview: middleware traži samo aktivnu sesiju.
        services.AddAccessAction<LabVisibilityEntryPolicy>(
            new ActionDefinition(
                LabVisibilityActions.Entry,
                ActionScope.Authenticated,
                null,
                false));

        // AUT-04: studentski prikaz objavljene laboratorije (Stojanović).
        services.AddAccessAction<StudentViewPolicy>(
            new ActionDefinition(
                LabVisibilityActions.StudentView,
                ActionScope.Course,
                "lab",
                false));

        // AUT-07: pregled pre objave samo za nastavnika kursa (Cvetojević).
        services.AddAccessAction<LabPreviewPolicy>(
            new ActionDefinition(
                LabVisibilityActions.Preview,
                ActionScope.Course,
                "lab",
                false));

        // AUT-04: evaluator ključ (Kovačević).
        services.AddAccessAction<EvaluatorKeyPolicy>(
            new ActionDefinition(
                LabVisibilityActions.KeyRead,
                ActionScope.Course,
                "lab",
                true));

        // KT2: upis evaluator ključa (Gajić, kartica 5). Do tada politika odbija sve.
        services.AddAccessAction<EvaluatorKeyWritePolicy>(
            new ActionDefinition(
                LabVisibilityActions.KeyWrite,
                ActionScope.Course,
                "lab",
                true));

        return services;
    }
}
