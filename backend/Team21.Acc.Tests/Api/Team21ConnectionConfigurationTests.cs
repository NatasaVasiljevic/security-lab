using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Team21.Acc.Api;
using Team21.Acc.Infrastructure.Courses.Data;
using Team21.Acc.Infrastructure.Groups.Data;

namespace Team21.Acc.Tests.Api;

[NonParallelizable]
public class Team21ConnectionConfigurationTests
{
    private const string ConnectionVariable = "ConnectionStrings__Team21";
    private const string EnvironmentVariable = "DOTNET_ENVIRONMENT";
    private const string SharedTarget = "Host=localhost;Database=team21_shared_config;Username=configuration_test";
    private const string HostOnlyTarget = "Host=localhost;Database=team21_host_config;Username=configuration_test";

    [TestCase("Development", SharedTarget)]
    [TestCase("Production", SharedTarget)]
    [TestCase("Production", null)]
    public void RuntimeAndEfUseTheSameExplicitTarget(string environment, string? sharedTarget)
    {
        var previousTarget = Environment.GetEnvironmentVariable(ConnectionVariable);
        var previousEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(ConnectionVariable, sharedTarget);
            Environment.SetEnvironmentVariable(EnvironmentVariable, environment);

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = environment, Args = []
            });
            builder.Configuration["ConnectionStrings:Team21"] = HostOnlyTarget;
            builder.AddTeam21Acc();

            using var provider = builder.Services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var runtimeCourses = scope.ServiceProvider.GetRequiredService<CoursesDbContext>();
            var runtimeGroups = scope.ServiceProvider.GetRequiredService<GroupsDbContext>();
            using var designTimeCourses = new CoursesDbContextFactory().CreateDbContext([]);
            using var designTimeGroups = new GroupsDbContextFactory().CreateDbContext([]);

            var runtimeTarget = sharedTarget ?? HostOnlyTarget;
            Assert.Multiple(() =>
            {
                Assert.That(runtimeCourses.Database.GetConnectionString() == runtimeTarget, Is.True, "Runtime Courses");
                Assert.That(runtimeGroups.Database.GetConnectionString() == runtimeTarget, Is.True, "Runtime Groups");
                Assert.That(designTimeCourses.Database.GetConnectionString() == sharedTarget, Is.True, "EF Courses");
                Assert.That(designTimeGroups.Database.GetConnectionString() == sharedTarget, Is.True, "EF Groups");
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(ConnectionVariable, previousTarget);
            Environment.SetEnvironmentVariable(EnvironmentVariable, previousEnvironment);
        }
    }
}
