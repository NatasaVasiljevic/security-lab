using Platform.AssignmentOverview.Application;
using Platform.AssignmentOverview.Contracts;
using Platform.AssignmentOverview.Infrastructure;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.Assignments.Contracts;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Infrastructure.Membership;

namespace Platform.Api.Modules.MyAssignments;

public static class MyAssignmentsModule
{
    /// <summary>
    /// ASN-02/ASN-07: lista dodela i zaključanost. Development koristi privremene podatke; ostala okruženja
    /// dobijaju servise koji vraćaju ishod "nedostupno" dok se ne povežu pravi moduli drugih timova.
    /// </summary>
    public static IServiceCollection AddMyAssignments(
        this IServiceCollection services,
        IHostEnvironment environment)
    {
        if (environment.IsDevelopment())
        {
            services.AddScoped<IMyAssignmentsService, MyAssignmentsService>();
            services.AddScoped<IAssignmentLockService, AssignmentLockService>();

            services.AddSingleton<IStudentCourseReader, DevelopmentStudentCourseReader>();
            services.AddSingleton<IAssignmentRepository, DevelopmentAssignmentRepository>();
            services.AddSingleton<IAssignmentPrerequisiteStore>(_ => DevelopmentLockData.CreatePrerequisiteStore());
            services.AddSingleton<IAttemptOutcomeReader, DevelopmentAttemptOutcomeReader>();
            services.AddSingleton<ICourseNameReader, DevelopmentCourseNameReader>();
        }
        else
        {
            services.AddScoped<IMyAssignmentsService, UnavailableMyAssignmentsService>();
            services.AddScoped<IAssignmentLockService, UnavailableAssignmentLockService>();

            // Nazivi kurseva iz modula Tima 21; on sam proverava članstvo pozivaoca.
            services.AddScoped<ICourseNameReader, Team21CourseNameReader>();
        }

        return services;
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
