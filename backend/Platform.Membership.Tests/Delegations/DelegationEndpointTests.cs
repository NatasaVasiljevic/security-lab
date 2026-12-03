using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Middleware;
using Platform.Access.Domain.Enums;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Courses;
using Platform.Membership.Tests.Testing;
namespace Platform.Membership.Tests.Delegations;
// ACC-07-6: endpoint-i za delegacije kroz celu aplikaciju (Access middleware + servis).
[TestFixture]
public sealed class DelegationEndpointTests
{
    private static readonly Guid Course = DevelopmentCourses.SecurityLab;
    private static readonly Guid Teacher = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid OtherTeacher = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Assistant = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid Student = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private InMemoryMembershipStore members = null!;
    private InMemoryDelegationStore delegations = null!;
    private readonly List<IDisposable> factories = [];
    [TearDown]
    public void DisposeFactories()
    {
        foreach (var factory in factories)
        {
            factory.Dispose();
        }
        factories.Clear();
    }
    [SetUp]
    public void Seed()
    {
        members = new InMemoryMembershipStore();
        members.Seed(Course, Teacher, MemberRole.Teacher);
        members.Seed(Course, Assistant, MemberRole.Assistant);
        members.Seed(Course, Student, MemberRole.Student);
        members.Seed(DevelopmentCourses.OtherCourse, OtherTeacher, MemberRole.Teacher);
        delegations = new InMemoryDelegationStore();
    }
    [Test]
    public async Task Unauthenticated_request_returns_401()
    {
        using var client = Client(callerId: null);
        var response = await client.PostAsJsonAsync(Url(), GrantBody("lab.read"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(delegations.All, Is.Empty);
    }
    [Test]
    public async Task Student_and_assistant_cannot_grant()
    {
        using var student = Client(Student);
        using var assistant = Client(Assistant);
        var byStudent = await student.PostAsJsonAsync(Url(), GrantBody("lab.read"));
        var byAssistant = await assistant.PostAsJsonAsync(Url(), GrantBody("lab.read"));
        Assert.That(byStudent.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(byAssistant.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(delegations.All, Is.Empty);
    }
    [Test]
    public async Task Teacher_grants_and_gets_201()
    {
        using var client = Client(Teacher);
        var response = await client.PostAsJsonAsync(Url(), GrantBody("attempt.review"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("granteeId").GetGuid(), Is.EqualTo(Assistant));
        Assert.That(json.RootElement.GetProperty("action").GetString(), Is.EqualTo("attempt.review"));
        Assert.That(json.RootElement.GetProperty("state").GetString(), Is.EqualTo("Active"));
        Assert.That(delegations.All.Single().GrantedBy, Is.EqualTo(Teacher));
    }
    [Test]
    public async Task Action_that_cannot_be_delegated_returns_400()
    {
        using var client = Client(Teacher);
        var response = await client.PostAsJsonAsync(Url(), GrantBody("course.member.enroll"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(delegations.All, Is.Empty);
    }
    [Test]
    public async Task Teacher_of_another_course_cannot_read_or_grant()
    {
        using var client = Client(OtherTeacher);
        var list = await client.GetAsync(Url());
        var grant = await client.PostAsJsonAsync(Url(), GrantBody("lab.read"));
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(grant.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }
    [Test]
    public async Task Teacher_revokes_once_then_gets_409()
    {
        var delegation = CourseDelegation.Grant(
        Course,
        Assistant,
        "lab.read",
        Teacher,
        DateTimeOffset.UtcNow.AddMinutes(-1),
        DateTimeOffset.UtcNow.AddDays(1));
        delegations.Seed(delegation);
        using var client = Client(Teacher);
        var first = await client.PostAsync($"{Url()}/{delegation.Id}/revoke", null);
        var second = await client.PostAsync($"{Url()}/{delegation.Id}/revoke", null);
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }
    [Test]
    public async Task Unknown_delegation_returns_404()
    {
        using var client = Client(Teacher);
        var response = await client.PostAsync($"{Url()}/{Guid.NewGuid()}/revoke", null);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }
    [Test]
    public async Task Teacher_lists_delegations_of_the_course()
    {
        delegations.Seed(CourseDelegation.Grant(
        Course,
        Assistant,


        "lab.read",
        Teacher,
        DateTimeOffset.UtcNow.AddMinutes(-1),
        DateTimeOffset.UtcNow.AddDays(1)));
        using var client = Client(Teacher);
        var response = await client.GetAsync(Url());
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("delegations").GetArrayLength(), Is.EqualTo(1));
    }
    private static string Url() => $"/api/courses/{Course}/delegations";
    private static object GrantBody(string action) => new
    {
        granteeId = Assistant,
        action,
        expiresAt = DateTimeOffset.UtcNow.AddDays(7)
    };
    private HttpClient Client(Guid? callerId)
    {
        var factory = new ApiFactory(callerId, members, delegations);
        factories.Add(factory);
        return factory.CreateClient();
    }
    private sealed class ApiFactory(
    Guid? callerId,
    InMemoryMembershipStore members,
    InMemoryDelegationStore delegations) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:DevSubjectId"] = callerId?.ToString(),
                ["ConnectionStrings:Membership"] = ""
            }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMembershipStore>();
                services.AddSingleton<IMembershipStore>(members);
                services.RemoveAll<IDelegationStore>();
                services.AddSingleton<IDelegationStore>(delegations);
                // Isti pozivalac za Access middleware (RequireAccess) i za servis.
                services.RemoveAll<IAccessSubjectProvider>();
                services.AddSingleton<IAccessSubjectProvider>(new TestAccessSubjectProvider(callerId));
                services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton<IAccountStatusReader>(
                new FakeAccountStatusReader().With(Assistant, AccountState.Active));
            });
        }
    }
}