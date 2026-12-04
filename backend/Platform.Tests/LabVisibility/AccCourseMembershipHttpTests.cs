using System.Net;
using Platform.Identity.Services.Sessions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Services.Identity;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.TestSupport;

using AccessCourseRole = Platform.Access.Domain.Enums.CourseRole;

namespace Platform.Tests.LabVisibility;

[TestFixture]
public sealed class AccCourseMembershipHttpTests
{
    private static readonly Guid CourseId =
        Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private static readonly Guid DraftLabId =
        Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");

    private static readonly Guid PublishedLabId =
        Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

    [TestCase("preview", LabPreviewHostFactory.Teacher, false)]
    [TestCase("student-view", LabPreviewHostFactory.Student, false)]
    [TestCase("preview", LabPreviewHostFactory.Teacher, true)]
    [TestCase("student-view", LabPreviewHostFactory.Student, true)]
    public async Task MembershipLossOrAccFailure_DeniesAccess(string endpoint, string user, bool accFailure)
    {
        var reader = new ChangeableMembershipReader();

        using var baseFactory = new LabPreviewHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMembershipReader>();
                services.AddSingleton<IMembershipReader>(reader);

                // Ovi testovi namerno koriste ACC adapter i u Development okruzenju.
                services.RemoveAll<Platform.LabVisibility.Contracts.ICourseMembership>();
                services.AddSingleton<
                    Platform.LabVisibility.Contracts.ICourseMembership,
                    Platform.LabVisibility.Infrastructure.Membership.AccCourseMembership>();
            }));

        using var client = factory.CreateClient();

        var labId = endpoint == "preview"
            ? DraftLabId
            : PublishedLabId;

        var state = endpoint == "preview"
            ? LabVisibilityState.Draft
            : LabVisibilityState.Published;

        factory.Services.GetRequiredService<InMemoryLabPublicContentReader>().Save(TestLabs.NewLab(labId, CourseId, Guid.Parse(LabPreviewHostFactory.Teacher), state, "Test laboratorija", "Provera ACC članstva", [TestLabs.NewTask("t1", 1, "Pitanje", ["A", "B"])]));

        // Korisnik je aktivan član kursa i ima pristup.
        using var allowed = await GetAsync(client, labId, endpoint, user);

        Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        // Simuliramo uklanjanje sa kursa ili prekid ACC servisa.
        if (accFailure)
            reader.Fail = true;
        else
            reader.Enrolled = false;

        // Ista sesija više ne sme da omogući pristup.
        using var denied = await GetAsync(client, labId, endpoint, user);

        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await denied.Content.ReadAsStringAsync(),
            Does.Not.Contain("Test laboratorija"));
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, Guid labId, string endpoint, string user)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/labs/{labId:D}/{endpoint}");

        request.Headers.Add("Cookie", $"{SessionCookie.Name}={user}");

        return await client.SendAsync(request);
    }

    private sealed class ChangeableMembershipReader : IMembershipReader
    {
        public bool Enrolled { get; set; } = true;
        public bool Fail { get; set; }

        public ValueTask<CourseMembership?> GetAsync(Guid accountId, Guid courseId, CancellationToken cancellationToken = default)
        {
            if (Fail)
                throw new InvalidOperationException("ACC unavailable");

            if (!Enrolled || courseId != CourseId)
                return ValueTask.FromResult<CourseMembership?>(null);

            var role = accountId.ToString("D") ==
                LabPreviewHostFactory.Teacher
                ? AccessCourseRole.Teacher
                : AccessCourseRole.Student;

            CourseMembership membership = new(accountId, courseId, role, MembershipStatus.Active, new HashSet<string>());

            return ValueTask.FromResult<CourseMembership?>(membership);
        }
    }
}
