using Platform.AssignmentOverview.Application;
using Platform.AssignmentOverview.Contracts;
using Platform.AssignmentOverview.Infrastructure;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.Assignments.Contracts;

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
}
