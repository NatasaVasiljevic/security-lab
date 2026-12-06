using Team21.Acc.Api;
using Team21.Acc.Core.Courses;
using Team21.Acc.Infrastructure.Courses.Services;
using Platform.Api.Security.RevisionAuthorization;
using Team21.Acc.Core.Interfaces;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Api.Modules.Team21.Integration;
using Platform.Api.Security.AccessAudit;
using Platform.Api.Security.AccessPolicies;
using Platform.Api.Security.IdentityAccess;
using Platform.Api.Modules.Kt1;
using Platform.Api.Modules.Assignments;
using Platform.Api.Modules.Assignments.Commands;
using Platform.Api.Modules.Competencies;
using Platform.Api.Modules.Administration.Api;
using Platform.Api.Modules.Access.Api;
using Platform.Api.Modules.Access.Development;
using Platform.Api.Modules.Access.Integration;
using Platform.Api.Modules.RevisionReviews;
using Platform.Api.Modules.SessionSecurity;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Infrastructure;

using Platform.LaboratoryPersistence.Composition;
using Platform.Api.Modules.Laboratories;
using Platform.Api.Modules.LabLocalization;
using Platform.Api.Modules.Identity.Federation;
using Platform.Access.Application.Options;
using Platform.Access.Middleware;
using Platform.Api.Modules.MyAssignments;
using Platform.Api.Modules.AssignmentPrerequisites;

using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Authorization;
using Platform.Api.Development;
using Platform.Api.Endpoints;
using Platform.Api.Endpoints.Identity;
using Platform.Api.Middleware;
using Platform.Api.Modules.Identity.RateLimiting;
using Platform.Api.Security.LabAccess;
using Platform.Api.Services.Audit;
using Platform.Api.Modules.Audit;
using Platform.Audit.Application;
using Platform.Audit.Composition;
using Platform.Authoring.Composition;
using Platform.Competencies.Composition;
using Platform.Authoring.Application;
using Platform.Identity.Composition;
using Platform.Identity.Persistence;
using Platform.Identity.Persistence.Mfa;
using Platform.Membership.Infrastructure.Persistence;
using Platform.Identity.Services;
using Platform.Identity.Services.Audit;
using Platform.Identity.Interfaces.Access;
using Platform.Identity.Services.Access;
using Platform.LabVisibility.Composition;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.Api.Modules.Membership;
using Platform.LabVisibility.Infrastructure.Policies;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.Laboratories.Infrastructure.Persistence;
using Platform.Prerequisites.Application;
using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Infrastructure;
using Platform.Identity.Interfaces.Accounts;

using Platform.Api.Security.AuthoringAccess;
using Platform.Identity.Development;
using Platform.Identity.Services.Csrf;

using LabVisibilityCourseRole = Platform.LabVisibility.Contracts.CourseRole;
using MembershipCourseReader = Platform.Membership.Contracts.ICourseReader;
using PlatformAccessDecision = Platform.Access.Contracts.IAccessDecision;
using Team21AccountStatusReader = Team21.Acc.Core.Groups.Visibility.Interfaces.IAccountStatusReader;
using Team21MembershipReader = Team21.Acc.Core.Groups.Visibility.Interfaces.ICourseMembershipReader;
using Platform.Api.Modules.AssignmentsAccess;

var builder = WebApplication.CreateBuilder(args);
builder.AddTeam21Acc();
builder.Host.UseDefaultServiceProvider(options =>
{
    options.ValidateScopes = true;
    options.ValidateOnBuild = true;
});

if (builder.Environment.IsDevelopment())
{
    builder.Configuration.AddLocalEnvFile();
    builder.Configuration.AddUserSecrets<PlatformIdentityDbContext>(optional: true);
}

// Access module
// ACC-02: clanstvo u kursu (Platform.Membership); radnja i politika se prijavljuju pre AddAccessControl() (strogi ACC-05).
builder.Services.AddMembership(builder.Environment);
builder.Services.AddSingleton<Platform.Membership.Contracts.ICourseEnrollmentLock, Team21CourseEnrollmentLock>();
builder.Services.Replace(ServiceDescriptor.Scoped<MembershipCourseReader, Team21CourseReader>());

if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Team21:SeedTeacherDemo"))
{
    // Run after the Team 21 demo course seed registered by AddTeam21Acc().
    builder.Services.AddHostedService<Team21DevelopmentTeacherSeed>();
}

var attempts = builder.Services.AddRuntimeAttempts(builder.Configuration);
if (attempts.Error is { } attemptError) return RejectCourseworkStartup(attemptError);
var attemptsEnabled = attempts.Enabled;
var accessAuditRegistration = builder.Services.AddCentralAccessAudit();
builder.Services.AddRevisionAuthorization();
builder.Services.AddRevisionAccessPolicies();
builder.Services.AddAccessAspNet();

var kt1 = Kt1Endpoints.ReadConfiguration(builder.Environment, builder.Configuration);
if (kt1.Error is { } kt1Error) return RejectCourseworkStartup(kt1Error);
var kt1Enabled = kt1.Enabled;

if (kt1Enabled)
    builder.Services.AddCourseworkKt1();

// Continue with the rest of your existing registrations...
// Identity (#261): one entry point for IDN-01..IDN-08, the ACC-05 request subject and the IDN-04 ASP.NET Identity store.
builder.Services.AddIdentityModule(builder.Configuration);

builder.Services.AddAudit(builder.Configuration);
// AUD-06 S-15 (#450): zaštićeno čitanje kursnog audita; HTTP ruta je MapCourseAuditEvents() ispod (#441).
builder.Services.AddCourseAuditViewQueries();
// AUD-06 S-14 / SEC-04: limit po nalogu za istu rutu (429 posle Access odluke, pre S-15).
builder.Services.AddCourseAuditRateLimit();
builder.Services.AddScoped<IAuditContextProvider, ServerAuditContextProvider>();

// PRG-04 uses its own schema, but can share the already configured PostgreSQL server.
// A dedicated Competencies connection takes precedence when deployment supplies one.
var competenciesConnectionString = builder.Configuration.GetConnectionString("Competencies");
if (string.IsNullOrWhiteSpace(competenciesConnectionString))
    competenciesConnectionString = builder.Configuration.GetConnectionString("Laboratories");

builder.Services.TryAddCompetencyPersistence(competenciesConnectionString);

builder.Services.AddAuthoring();
builder.Services.AddScoped<Platform.Authoring.Application.ILaboratoryDirectory, Platform.Api.Modules.Authoring.LaboratoryDirectoryAdapter>();
// AUT-01/AUT-06: drafts in PostgreSQL (schema authoring_drafts) when the connection string is set; in-memory otherwise.
var authoringConnectionString = builder.Configuration.GetConnectionString("Authoring");
if (!string.IsNullOrWhiteSpace(authoringConnectionString))
    builder.Services.AddAuthoringPersistence(authoringConnectionString);
builder.Services.AddLabVisibility();
builder.Services.AddIdentityRateLimiting(builder.Configuration);
builder.Services.AddControllers();
// US-15 / SEC-03: antiforgery makes and checks the CSRF token pair. AuthController writes the cookie itself with
// Secure always on (CsrfToken.Options), so SameAsRequest only keeps antiforgery from refusing plain HTTP in dev and tests.
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = CsrfToken.HeaderName;
    options.Cookie.Name = CsrfToken.CookieName;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    // The token is read only from X-CSRF-TOKEN. The check runs before the ADM-08 body size limit and every other
    // module limit, so antiforgery must never read (buffer) a form body to look for the token there.
    options.SuppressReadingTokenFromFormBody = true;
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddLaboratoriesPersistence(
builder.Configuration.GetConnectionString("Laboratories"));
builder.Services.AddRevisionReviews();
// ASN-05: assignment list (action, policy and subject provider must be registered before AddAccessControl()).
builder.Services.AddAssignments(builder.Environment);
// ASN-04 / ASN-06 (Team 15, member 5): start attempt and deadline extension commands, their audit adapter and
// fail-closed defaults for ports owned by other members. After AddAssignments, before AddAccessControl().
// ASN-04 / ASN-06 (Team 15, member 4): the real authorization adapters. They must be registered after
// AddAssignments and before AddAssignmentCommands, so they win over the Development ports.
builder.Services.AddAssignmentsAccess();
// ASN-04 / ASN-06 (Team 15, member 5): commands, audit adapter and API.
builder.Services.AddAssignmentCommands(builder.Environment);
builder.Services.AddRevisionSecurityPersistence(builder.Configuration.GetConnectionString("Laboratories"));

builder.Services
    .AddAccessPolicy<PublicHealthReadPolicy>(AccessActions.PublicInfoRead.Id)
    .AddAccessAction<CreateAccountPolicy>(
        new ActionDefinition(
            CreateAccountPolicy.ActionId,
            ActionScope.Authenticated,
            null,
            false))
    //AUT-01: only an authenticated author can create a draft
    .AddAccessAction<AuthoringAuthorPolicy>(
        new ActionDefinition(
            AuthoringActions.DraftEdit,
            ActionScope.Course,
            AuthoringActions.DraftResourceType,
            false
        )
    )
    .AddAccessAction<AuthoringAuthorPolicy>(
        new ActionDefinition(
            AuthoringActions.DraftList,
            ActionScope.Authenticated,
            null,
            false
        )
    )
    .AddAccessAction<AuthoringAuthorPolicy>(
        new ActionDefinition(
            AuthoringActions.DraftRead,
            ActionScope.Course,
            AuthoringActions.DraftResourceType,
            false
        )
    )
    .AddAccessAction<AuthoringAuthorPolicy>(
        new ActionDefinition(
            AuthoringActions.DraftCreate,
            ActionScope.Authenticated,
            null,
            false))
    .AddAccessAction<AuthoringAuthorPolicy>(
        new ActionDefinition(
            AuthoringActions.TemplateList,
            ActionScope.Authenticated,
            null,
            false))
    .AddAccessAction<AuthoringAuthorPolicy>(
        new ActionDefinition(
            AuthoringActions.TemplateCopy,
            ActionScope.Course,
            AuthoringActions.TemplateResourceType,
            false));

// AUT-04 / AUT-07 / #185: LabVisibility radnje i politike, pre AddAccessControl() (strogi ACC-05).
builder.Services.AddLabVisibilityAccess();

// IDN-08: login via an external OIDC identity (IFederatedLoginService is registered by AddIdentityModule)
var oidcEnabled = builder.Services.AddOidcFederation(builder.Configuration, builder.Environment);

// IDN-03: politika i subjekat iz sesije za centralni ACC-05 middleware (pre AddAccessControl).
builder.Services.AddIdentityAuthenticationAccess();
builder.Services.AddIdentitySessionAccess();
builder.Services.AddSessionSecurity();

// Team 21: the current actor comes from the validated session (IIdentityContext is registered by IdentityModule).
builder.Services.Replace(
    ServiceDescriptor.Scoped<ICurrentActor, SessionCurrentActor>());
builder.Services.Replace(
    ServiceDescriptor.Scoped<Team21AccountStatusReader, SessionAccountStatusReader>());
builder.Services.Replace(ServiceDescriptor.Scoped<ICourseAuthorization, Team21CourseAuthorization>());
builder.Services.AddScoped<ICourseAudit, TransactionalCourseAudit>();
builder.Services.AddScoped<Team21.Acc.Core.Groups.Interfaces.IGroupMutationAudit, TransactionalGroupAudit>();
builder.Services.AddScoped<Team21.Acc.Core.Groups.Interfaces.IGroupDenialAudit, Acc06DenialAudit>();
builder.Services.AddScoped<Team21.Acc.Core.Groups.Visibility.Interfaces.IMaterialReadDenialAudit, Acc06DenialAudit>();

if (builder.Environment.IsDevelopment())
{
    builder.Services.Replace(ServiceDescriptor.Scoped<Team21MembershipReader>(services =>
        Team21CourseMembershipReader.ForDevelopment(
            services.GetRequiredService<Platform.Membership.Application.IMembershipStore>(),
            services.GetRequiredService<ILogger<Team21CourseMembershipReader>>())));
}
else
{
    builder.Services.Replace(ServiceDescriptor.Scoped<Team21MembershipReader, Team21CourseMembershipReader>());
}

builder.Services.AddScoped<LabCaller>();

// ASN-02: lista dodela studenta
builder.Services.AddMyAssignments(builder.Environment, builder.Configuration);

// ASN-07: nastavnik kursa postavlja preduslove (posle AddMyAssignments, pre AddAccessControl).
builder.Services.AddAssignmentPrerequisiteManagement(builder.Environment);

// Laboratories modul
builder.Services.AddLaboratories(builder.Environment, builder.Configuration);
builder.Services.AddCatalog(builder.Configuration);
// Use the official LAB-01 repository contract. Never silently persist to memory in production.
if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("Authoring")))
{
    builder.Services.AddLaboratoryPersistence(builder.Configuration);
    builder.Services.AddScoped<ILaboratoryRepository, PostgresLaboratoryRepository>();
    builder.Services.AddScoped<IPrerequisiteRepository, LabPrerequisiteStoreAdapter>();
}
else if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSingleton<ILaboratoryRepository, InMemoryLaboratoryRepository>();
    builder.Services.AddSingleton<IPrerequisiteRepository, InMemoryPrerequisiteRepository>();
}
else
{
    // Keep unrelated API routes available, but never silently write laboratories to memory.
    builder.Services.AddSingleton<ILaboratoryRepository, UnavailableLaboratoryRepository>();
    builder.Services.AddSingleton<IPrerequisiteRepository, UnavailablePrerequisiteRepository>();
}

// LAB-06: prerequisite access service
builder.Services.AddScoped<
    IPrerequisiteAccessService,
    PrerequisiteAccessService>();

// LAB-06: fail-closed provider until real completion data is integrated
builder.Services.AddSingleton<
    ICompletedLaboratories,
    NoCompletedLaboratories>();

// LAB-07: lokalizacija laboratorija
builder.Services.AddLabLocalizationModule();

// Kreiranje aplikacije
var administration = builder.Services.AddPersistentCourseAdministration(builder.Configuration);
if (administration.Error is { } administrationError) return RejectCourseworkStartup(administrationError);
var administrationEnabled = administration.Enabled;
builder.Services.AddSingleton(new AccessConfigurationOptions
{
    RequirePolicyCoverage = true,
    ActionsWithoutPolicy = new HashSet<string>(StringComparer.Ordinal)
    {
        AccessActions.PublicCatalogRead.Id,
        AccessActions.SystemConfigManage.Id,
        AccessActions.ResultsSensitiveRead.Id
    }
});
builder.Services.AddPrg04CompetencyOperations();
// ACC-08: probni izvori clanstva i resursa. Rade samo u Development uz Access__DevelopmentSources=true.
builder.Services.AddAccessDevelopmentSources(builder.Environment, builder.Configuration);
if (!builder.Environment.IsDevelopment())
{
    builder.Services.AddSingleton<ICourseStatusAttributeReader, Team21CourseStatusAttributeReader>();
}

// LAB-06: registracija akcija i politike autorizacije
builder.Services.AddAccessAction<PrerequisiteModificationPolicy>(
    new ActionDefinition(
        PrerequisiteActions.Add,
        ActionScope.Course,
        "laboratory",
        true));

builder.Services.AddAccessAction<PrerequisiteModificationPolicy>(
    new ActionDefinition(
        PrerequisiteActions.Remove,
        ActionScope.Course,
        "laboratory",
        true));

builder.Services.AddAccessAction<PrerequisiteModificationPolicy>(
    new ActionDefinition(
        PrerequisiteActions.Read,
        ActionScope.Course,
        "laboratory",
        true));

builder.Services.AddDefaultContextualRules();
builder.Services.AddAccessControl();
if (builder.Services.AddRevisionRequestIdentity().Error is { } revisionIdentityError)
{
    Console.Error.WriteLine(revisionIdentityError.Message);
    return 1;
}
if (builder.Services.AddTeam21SessionAccess().Error is { } team21AccessError)
{
    Console.Error.WriteLine(team21AccessError.Message);
    return 1;
}

if (kt1Enabled && !builder.Services.AddKt1RequestIdentity())
    return RejectCourseworkStartup("Register the shared subject provider before KT1.");
if (attemptsEnabled && !builder.Services.AddAttemptResourceResolution())
    return RejectCourseworkStartup("ACC-04 requires a shared singleton resource resolver.");

//AUT-06: register the resolver that identifies the caller from the validated session
builder.Services.AddKeyedScoped<IRequestSubjectResolver, AuthoringSessionSubjectResolver>("AuthoringSession");
AuthoringAccessSubjectProvider.Register(builder.Services);
if ((administrationEnabled || attemptsEnabled) && !builder.Services.AddAdministrationRequestIdentity())
    return RejectCourseworkStartup("Register the shared subject provider before Coursework.");
if (!builder.Services.TryAddPrg04RequestIdentity())
{
    Console.Error.WriteLine("Register the platform subject provider before PRG-04 identity.");
    return 1;
}
// ACC-08: decorate only after all identity provider decorators have selected the final subject.
var subjectRegistration = builder.Services.AddSystemRoleSubjectProvider();
if (subjectRegistration.Error is null &&
    Acc08DevelopmentEndpoints.Enabled(builder.Environment, builder.Configuration))
{
    subjectRegistration = builder.Services.AddAcc08DevelopmentEndpoints();
}
if (subjectRegistration.Error is { } subjectRegistrationError)
{
    Console.Error.WriteLine($"Access startup validation failed ({subjectRegistrationError.Code}). {subjectRegistrationError.Message}");
    return 1;
}

var app = builder.Build();
if ((accessAuditRegistration.Error ?? app.Services.ValidateAccessConfiguration().Error) is { } configurationError)
{
    return await RejectAccessStartupAsync(app, configurationError);
}

if ((await app.Services.ValidateTeam21SessionIdentityAsync()).Error is { } team21IdentityError)
{
    Console.Error.WriteLine(team21IdentityError.Message);
    await app.DisposeAsync();
    return 1;
}

// ASN-07 (R-1, R-3): na rutama ASN-02/ASN-07 neuhvaćen izuzetak (baza, timeout) daje 503 bez detalja, i u Developmentu.
app.UseUnhandledExceptionResponse();

app.UseRouting();

// AUD-01/AUD-04 (S-10): correlation ID za svaki zahtev; odmah posle UseRouting(), pre CSRF, sesije, Access-a i rate limita
app.UseCorrelationContext();

app.UseEvaluatorKeyNoStore();

// US-15 / SEC-03: right after routing and correlation, before session checks, Access, rate limiting, audit and
// authentication, so a refused request has no side effect (US-14: the session is not extended). The token is bound
// to the session cookie (CsrfSessionBinding), not to HttpContext.User.
app.UseMiddleware<CsrfProtectionMiddleware>();
if (administrationEnabled || attemptsEnabled) app.UseMiddleware<AdministrationResponseMiddleware>();
// Preserve KT1's non-enumerating public denial contract using the same central decider.
if (kt1Enabled) app.UseMiddleware<Kt1AccessContractMiddleware>();
// Identity and catalog routes retain their invalid-session response before ACC-05 checks access.
app.UseWhen(
    context => IdentitySessionSubjectProvider.IsIdentityRoute(context) || CatalogModule.RequiresSession(context),
    routes => routes.UseMiddleware<SessionCheckMiddleware>());
// AUT-06: Authoring uses the validated session to identify the caller.
app.UseWhen(AuthoringAccessSubjectProvider.AppliesTo, authoring => authoring.UseMiddleware<SessionCheckMiddleware>());
// Team 21 (ACC-01/ACC-06) routes validate the real session before ACC-05 checks access.
app.UseTeam21SessionBeforeAccess();
app.UseAccessControl();
if (administrationEnabled || attemptsEnabled) app.UseMiddleware<AdministrationBodyLimitMiddleware>();


// Identity Rate Limiting
app.UseIdentityRateLimiting();

// IDN-08: the OIDC handler processes /api/auth/oidc/callback here. KT1 adds the same middleware itself.
if (oidcEnabled && !kt1Enabled)
    app.UseAuthentication();

if (kt1Enabled)
{
    app.UseAuthentication();
    // Only the explicitly enabled simulator maps these namespaced Access actions.
    app.MapCourseworkKt1();
}

// IDN-01: politike i endpoint za kreiranje naloga
app.MapAccountEndpoints();

app.MapAcc08DevelopmentEndpoints(app.Environment, app.Configuration);


// ACC-02: upis studenta u kurs
await app.MapMembershipAsync();
// ASN-02: lista dodela prijavljenog studenta
app.MapMyAssignmentsEndpoints();
// ASN-07: preduslovi dodela kursa, samo za nastavnika tog kursa
app.MapAssignmentPrerequisiteEndpoints();

// AUD-06: GET /api/courses/{courseId}/audit-events (S-15 nad S-07); asistent samo uz delegaciju (ACC-07).
app.MapCourseAuditEvents();
// AUT-06: radnje i politike za sablone laboratorija, pa endpointi
app.MapAuthoringEndpoints();

// AUT-04/AUT-07: radnje i politike za prikaz laboratorije

// Probni nalozi samo za lokalni razvoj
if (app.Environment.IsDevelopment())
{
    // AUT-04/AUT-07 demo kurs: nastavnici su 1111 (X-Test-User i testovi) i 4444 (teacher@example.com,
    // pravi nalog iz DevelopmentAccountSeeder za prijavu kroz frontend), 2222 je student, 3333 nije na kursu.
    var demoCourse = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    var membership = app.Services.GetRequiredService<InMemoryCourseMembership>();
    membership.Set(demoCourse, Guid.Parse("11111111-1111-1111-1111-111111111111"), LabVisibilityCourseRole.Teacher);
    membership.Set(demoCourse, Guid.Parse("44444444-4444-4444-4444-444444444444"), LabVisibilityCourseRole.Teacher);
    membership.Set(demoCourse, Guid.Parse("22222222-2222-2222-2222-222222222222"), LabVisibilityCourseRole.Student);

    // ASN-02: razvojni upisi liste "Moji zadaci" i u centralnom citacu clanstava (provera upisa tima 13).
    app.Services.SeedMyAssignmentsDevelopmentMemberships();
    app.Services.SeedPrerequisiteManagementDevelopmentTeacher();

    // ASN-07: migracija i razvojni preduslovi u PostgreSQL-u, samo uz AssignmentPrerequisites__UseDatabase=true.
    await app.PrepareMyAssignmentsDevelopmentDatabaseAsync(app.Lifetime.ApplicationStopping);

    // AUT-04: demo laboratorije 4444 (objavljena) i 5555 (nacrt); sa ConnectionStrings:LabVisibility idu u PostgreSQL.
    await app.Services.SeedLabVisibilityDemoAsync();
    var searchDemo = await app.Services.SeedLaboratorySearchDemoAsync(app.Lifetime.ApplicationStopping);
    if (searchDemo is not PersistenceResult<bool>.Success)
    {
        bool stopping = app.Lifetime.ApplicationStopping.IsCancellationRequested;
        if (!stopping)
            app.Logger.LogError("LAB-05 demo data could not be seeded.");
        await app.DisposeAsync();
        return stopping ? 0 : 1;
    }

    // US-02 and US-09: keep local automatic setup by default and allow externally applied migrations.
    var migrateIdentity = builder.Configuration.GetValue("Identity:Development:MigrateOnStartup", true);
    var seedIdentity = builder.Configuration.GetValue("Identity:Development:SeedOnStartup", true);
    var startupCancellation = app.Lifetime.ApplicationStopping;
    // REV-05: with LabDemo:Enabled and ConnectionStrings:Laboratories, apply the REV migrations before the policy seed.
    if (builder.Configuration.GetValue("Revisions:Development:MigrateOnStartup", true))
        await app.Services.ApplyRevisionMigrationsAsync(startupCancellation);
    await app.Services.SeedCoursePublishPoliciesAsync(startupCancellation);
    // LAB-07: šema prevoda (lab_localization) uz ConnectionStrings:Laboratories; demo podaci: scripts/lab07/seed.ps1.
    await app.MigrateLabLocalizationForDevelopmentAsync(startupCancellation);
    if (migrateIdentity && await app.ApplyIdentityMigrationsAsync(startupCancellation))
    {
        // IDN-03: the Audit record of a status change is written in the identity transaction,
        // so the audit schema must exist in the same database.
        try
        {
            await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(
                builder.Configuration.GetConnectionString(IdentityModule.ConnectionStringName)!, startupCancellation);
        }
        catch (Exception ex) when (!startupCancellation.IsCancellationRequested && DatabaseFailures.IsUnavailable(ex))
        {
            app.Logger.LogWarning("The audit schema was not migrated because the database was unavailable ({ErrorType}).",
                ex.GetType().Name);
        }

        if (seedIdentity)
            await app.SeedDevelopmentAccountsAsync(startupCancellation);
    }
    else if (!migrateIdentity && seedIdentity && await app.IdentitySeedDatabaseReadyAsync(startupCancellation))
    {
        await app.SeedDevelopmentAccountsAsync(startupCancellation);
    }
    // REV-05 demo: teacher2, course grants and four revisions; after the account and policy seeds.
    await app.Services.SeedRevisionReviewDemoAsync(startupCancellation);
    // AUT-01/AUT-06: create the authoring_drafts schema only when asked (Authoring:MigrateOnStartup=true).
    // Not automatic: ConnectionStrings:Authoring is shared with Platform.LaboratoryPersistence, whose tests call
    // EnsureCreated, and EnsureCreated does nothing once any other table exists in the database.
    if (!string.IsNullOrWhiteSpace(authoringConnectionString) && builder.Configuration.GetValue<bool>("Authoring:MigrateOnStartup"))
    {
        try
        {
            await AuthoringPersistenceExtensions.MigrateAuthoringDatabaseAsync(authoringConnectionString);
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning("The authoring schema was not migrated: {Message}", ex.Message);
        }
    }
    // LAB-03 drugi demo kurs: 3333 je student samo ovde, ne na prvom kursu.
    // Primer: X-Test-User: 11111111-1111-1111-1111-111111111111:Teacher pravi laboratoriju na prvom kursu.
    var secondDemoCourse = LaboratoryDemoSeed.SecondDemoCourseId;
    membership.Set(secondDemoCourse, Guid.Parse("33333333-3333-3333-3333-333333333333"), LabVisibilityCourseRole.Student);
}

// Health endpoint
app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok",
    service = "security-lab-api",
    note = "Initial scaffold; not a production-ready laboratory platform"
}))
.AllowAnonymous()   // IDN-02 SessionCheckMiddleware
.RequireAccess(AccessActions.PublicInfoRead.Id);

// Downstream handlers read the validated session from HttpContext.Items.
app.UseWhen(
    context => !AuthoringAccessSubjectProvider.AppliesTo(context)
                && !AdministrationRequestIdentity.AppliesTo(context)
                && !Team21SessionAccessExtensions.IsTeam21Endpoint(context),
    otherRoutes => otherRoutes.UseMiddleware<SessionCheckMiddleware>());

app.MapControllers();
if (administrationEnabled) app.MapPersistentCourseAdministration();
if (attemptsEnabled) app.MapRuntimeAttempts();
app.MapLaboratories();
app.MapLabLocalizationModule();
app.MapCompetencyEndpoints();
app.MapCatalog(app.Configuration);
app.MapTeam21Acc();
app.MapRevisionReviews();
app.MapAssignments();
if (app.Environment.IsDevelopment())
{
    app.MapGet("/api/access/demo-deny", async (
        PlatformAccessDecision accessDecision,
        CancellationToken cancellationToken) =>
    {
        var decision = await accessDecision.DecideAsync(
            new AccessRequest(
                new SubjectRef("demo-student", AccountState.Active),
                "demo.unknown",
                null,
                Guid.NewGuid().ToString("N")),
            cancellationToken);

        // This DEVELOPMENT-ONLY diagnostic reports the engine's denial as data.
        // It never grants access to a resource; clients receive no secret data.
        return Results.Ok(new {
            outcome = decision.Outcome == AccessOutcome.Allow ? "allow" : "deny",
            denialReason = decision.DenialReason.ToString(),
            decision.CorrelationId
        });
    })
    .RequireAccess(AccessActions.PublicInfoRead.Id);
}

if (app.ValidateAccessEndpoints().Error is { } endpointError)
{
    return await RejectAccessStartupAsync(app, endpointError);
}

await app.RunAsync();
return 0;

static async Task<int> RejectAccessStartupAsync(WebApplication app, AccessError error)
{
    app.Logger.LogError("Access startup validation failed ({Code}). {Message}", error.Code, error.Message);
    await app.DisposeAsync();
    return 1;
}

static int RejectCourseworkStartup(string error)
{
    Console.Error.WriteLine(error);
    return 1;
}

public partial class Program { }
