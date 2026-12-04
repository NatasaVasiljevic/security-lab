using Platform.Access.Composition;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Membership.Application;
using Platform.Membership.Composition;
using Platform.Membership.Contracts;

namespace Platform.Api.Modules.Membership;

/// <summary>
/// ACC-02: jedino mesto gde se modul za članstvo povezuje sa Platform.Api.
/// Program.cs poziva samo AddMembership() i MapMembershipAsync(); sve ostalo je ovde,
/// u našem folderu, pa zajednički fajlovi ostaju netaknuti kada menjamo svoj kod.
/// </summary>
public static class MembershipApiExtensions
{
    /// <summary>Poziva se pre AddAccessControl() (strogi ACC-05).</summary>
    public static IServiceCollection AddMembership(
        this IServiceCollection services,
        IHostEnvironment environment)
    {
        services.AddMembershipModule(environment);

        // Status naloga iz Identity modula (IDN-03). Scoped, jer Identity citac koristi DbContext.
        services.AddScoped<IAccountStatusReader, IdentityAccountStatusReader>();

        // ACC-02-4 / ACC-05: radnja upisa i njena politika se prijavljuju ovde, pre AddAccessControl(),
        // jer Access posle toga zamrzava katalog radnji i registar politika (isto kao AddLabVisibilityAccess).
        services.AddAccessAction<EnrollCourseMemberPolicy>(
            new ActionDefinition(
                MembershipActions.EnrollMember,
                ActionScope.Course,
                MembershipActions.CourseResourceType,
                IsPrivileged: true));


        // ACC-07-3: radnje za delegacije i njihova politika (nastavnik kursa ili administrator),
        // takođe pre AddAccessControl() (strogi ACC-05).
        services.AddAccessAction<ManageCourseDelegationsPolicy>(
            new ActionDefinition(
                DelegationActions.Grant,
                ActionScope.Course,
                DelegationActions.CourseResourceType,
                IsPrivileged: true));

        services.AddAccessAction<ManageCourseDelegationsPolicy>(
            new ActionDefinition(
                DelegationActions.Revoke,
                ActionScope.Course,
                DelegationActions.CourseResourceType,
                IsPrivileged: true));

        services.AddAccessAction<ManageCourseDelegationsPolicy>(
            new ActionDefinition(
                DelegationActions.Read,
                ActionScope.Course,
                DelegationActions.CourseResourceType,
                IsPrivileged: false));

        // ACC-07, samo Development i samo uz Membership__Development__SeedDelegationDemo=true: probni nastavnik
        // i saradnik na kursu WEB-2026 dok ACC-03 nema vlasnika. AddMembership() se u Program.cs poziva posle
        // AddTeam21Acc(), pa ovaj seed radi posle seed-a kurseva Tima 21.
        if (environment is not null && environment.IsDevelopment())
        {
            services.AddHostedService<DelegationDevelopmentDemoSeed>();
        }

        return services;
    }

    public static async Task MapMembershipAsync(this WebApplication app)
    {
        // ACC-02-3: POST /api/courses/{courseId}/members
        app.MapMembershipEndpoints();
        // ACC-07-6: /api/courses/{courseId}/delegations
        app.MapDelegationEndpoints();

        // Samo lokalno: probni nastavnici u probnim kursevima (ako je baza podesena).
        if (app.Environment.IsDevelopment())
        {
            await app.Services.SeedMembershipDevelopmentDataAsync(app.Lifetime.ApplicationStopping);
        }
    }
}
