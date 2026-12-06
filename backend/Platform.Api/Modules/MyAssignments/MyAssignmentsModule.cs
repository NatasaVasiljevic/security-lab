using Platform.AssignmentOverview.Application;
using Platform.AssignmentOverview.Contracts;
using Platform.AssignmentOverview.Infrastructure;
using Platform.AssignmentOverview.Prerequisites;
using Platform.AssignmentPrerequisites.Composition;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.Assignments.Contracts;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Infrastructure.Membership;

namespace Platform.Api.Modules.MyAssignments;

public static class MyAssignmentsModule
{
    /// <summary>ASN-07: preduslovi se u Developmentu čuvaju u PostgreSQL-u kada je ovo true (podrazumevano: memorija).</summary>
    public const string UsePrerequisiteDatabaseKey = "AssignmentPrerequisites:UseDatabase";

    /// <summary>
    /// ASN-02: kada je true, kursevi studenta u Developmentu dolaze od modula kurseva (ACC-01) i centralnih
    /// članstava (ACC-02) umesto iz razvojnih podataka. Modul kurseva traži PostgreSQL, pa je podrazumevano false.
    /// </summary>
    public const string UseCourseMembershipKey = "MyAssignments:UseCourseMembership";

    /// <summary>
    /// ASN-02/ASN-07: lista dodela i zaključanost. Development koristi privremene podatke; ostala okruženja
    /// dobijaju servise koji vraćaju ishod "nedostupno" dok se ne povežu pravi moduli drugih timova.
    /// </summary>
    public static IServiceCollection AddMyAssignments(
        this IServiceCollection services,
        IHostEnvironment environment,
        IConfiguration? configuration = null)
    {
        if (environment.IsDevelopment())
        {
            services.AddScoped<IMyAssignmentsService, MyAssignmentsService>();
            services.AddScoped<IAssignmentLockService, AssignmentLockService>();

            if (configuration?.GetValue<bool>(UseCourseMembershipKey) == true)
            {
                services.AddScoped<IStudentCourseReader, MembershipStudentCourseReader>();
            }
            else
            {
                services.AddSingleton<IStudentCourseReader, DevelopmentStudentCourseReader>();
            }
            services.AddSingleton<IAssignmentRepository, DevelopmentAssignmentRepository>();

            // ASN-07: PostgreSQL skladište preduslova (AssignmentPrerequisites__UseDatabase=true), inače memorija.
            string? prerequisiteDatabase = PrerequisiteConnectionString(configuration);
            if (prerequisiteDatabase is null ||
                services.AddAssignmentPrerequisites(prerequisiteDatabase) != AssignmentPrerequisitesRegistration.Registered)
            {
                services.AddSingleton<IAssignmentPrerequisiteStore>(_ => DevelopmentLockData.CreatePrerequisiteStore());
            }

            services.AddSingleton<IAttemptOutcomeReader, DevelopmentAttemptOutcomeReader>();
            services.AddSingleton<ICourseNameReader, DevelopmentCourseNameReader>();
            services.AddSingleton<ILabTitleReader, DevelopmentLabTitleReader>();
            services.AddScoped<IAssignmentPrerequisiteGate, AssignmentPrerequisiteGate>();
        }
        else
        {
            services.AddScoped<IMyAssignmentsService, UnavailableMyAssignmentsService>();
            services.AddScoped<IAssignmentLockService, UnavailableAssignmentLockService>();

            // Nazivi kurseva iz modula Tima 21; on sam proverava članstvo pozivaoca.
            services.AddScoped<ICourseNameReader, Team21CourseNameReader>();
            services.AddSingleton<ILabTitleReader, UnavailableLabTitleReader>();
            services.AddScoped<IAssignmentPrerequisiteGate, UnavailablePrerequisiteGate>();
        }

        // ASN-07: the start of an attempt (ASN-04) goes through the prerequisite check on the server.
        // AssignmentAttemptsController uses this wrapper; StartAttemptService of Team 15 is unchanged inside it.
        services.AddScoped<GuardedStartAttemptService>();

        return services;
    }

    /// <summary>
    /// ASN-07, samo za Development: kada su preduslovi u PostgreSQL-u, primeni migraciju i upiši iste razvojne
    /// preduslove kao u memoriji. Ponovno pokretanje ne pravi duplikate. Nedostupna baza ne ruši pokretanje:
    /// upozorenje ide u log, a zahtevi za zaključanost vraćaju kontrolisan 503.
    /// </summary>
    public static async Task PrepareMyAssignmentsDevelopmentDatabaseAsync(
        this WebApplication app,
        CancellationToken cancellationToken)
    {
        if (!app.Configuration.GetValue<bool>(UsePrerequisiteDatabaseKey))
        {
            return;
        }

        if (PrerequisiteConnectionString(app.Configuration) is null)
        {
            app.Logger.LogWarning(
                "ASN-07: {Key}=true, ali nema ConnectionStrings:Assignments ni ConnectionStrings:Identity; preduslovi ostaju u memoriji.",
                UsePrerequisiteDatabaseKey);
            return;
        }

        AssignmentPrerequisitesDatabaseResult result = await AssignmentPrerequisitesDatabase.MigrateAndSeedAsync(
            app.Services,
            DevelopmentLockData.CreatePrerequisites(),
            cancellationToken);

        if (result.Status == AssignmentPrerequisitesDatabaseStatus.Ready)
        {
            app.Logger.LogInformation(
                "ASN-07: baza preduslova je spremna (novih razvojnih preduslova: {Added}).", result.AddedCount);
        }
        else
        {
            app.Logger.LogWarning(
                "ASN-07: baza preduslova nije dostupna; prikaz zaključanosti vraća 503 dok se baza ne pokrene.");
        }
    }

    // Connection string baze preduslova, ili null kada preduslovi ostaju u memoriji.
    private static string? PrerequisiteConnectionString(IConfiguration? configuration)
    {
        if (configuration is null || !configuration.GetValue<bool>(UsePrerequisiteDatabaseKey))
        {
            return null;
        }

        string? assignments = configuration.GetConnectionString("Assignments");
        string? connectionString = string.IsNullOrWhiteSpace(assignments)
            ? configuration.GetConnectionString("Identity")
            : assignments;

        return string.IsNullOrWhiteSpace(connectionString) ? null : connectionString;
    }

    /// <summary>
    /// ASN-02/ASN-05: samo za Development. Servis vidljivosti tima 13 proverava upis preko centralnog
    /// citaca clanstava (u Developmentu InMemoryCourseMembership), pa se tu upisuju isti razvojni upisi
    /// kao u DevelopmentStudentCourseReader. Inace bi razvojna lista bila prazna.
    /// </summary>
    public static IServiceProvider SeedMyAssignmentsDevelopmentMemberships(this IServiceProvider services)
    {
        var memberships = services.GetRequiredService<InMemoryCourseMembership>();

        foreach (var (studentId, courseIds) in DevelopmentAssignmentData.Enrollments)
        {
            foreach (var courseId in courseIds)
            {
                memberships.Set(Guid.Parse(courseId), Guid.Parse(studentId), CourseRole.Student);
            }
        }

        return services;
    }
}
