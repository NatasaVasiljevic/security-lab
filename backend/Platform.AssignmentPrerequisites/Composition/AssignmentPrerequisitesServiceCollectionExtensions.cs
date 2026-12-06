using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.AssignmentPrerequisites.Application;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Infrastructure.Persistence;

namespace Platform.AssignmentPrerequisites.Composition;

public enum AssignmentPrerequisitesRegistration
{
    Registered = 1,

    // Ništa nije registrovano; Program.cs odlučuje da li API sme da se pokrene bez ASN-07.
    MissingConnectionString = 2
}

public static class AssignmentPrerequisitesServiceCollectionExtensions
{
    public static AssignmentPrerequisitesRegistration AddAssignmentPrerequisites(
        this IServiceCollection services,
        string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return AssignmentPrerequisitesRegistration.MissingConnectionString;
        }

        services.AddDbContext<AssignmentPrerequisitesDbContext>(options =>
            options.UseAssignmentPrerequisitesNpgsql(connectionString));
        services.AddScoped<IAssignmentPrerequisiteStore, PostgresAssignmentPrerequisiteStore>();
        services.AddScoped<AssignmentPrerequisiteCatalog>();
        services.TryAddSingleton(TimeProvider.System);

        return AssignmentPrerequisitesRegistration.Registered;
    }
}
