using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Platform.Api.Modules.Access;
using Platform.Api.Modules.Kt1;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Persistence;

namespace Platform.Coursework.Tests;

public sealed partial class AdministrationHttpTests
{
    [Test]
    public async Task Acc04UsesPersistentMembershipAndRejectsSameSessionAfterLeavingCourse()
    {
        await factory.DisposeAsync();
        factory = new(connection, environment: "Production", attempts: true,
            membershipProvider: false, persistentMembership: true);
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<MembershipDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
        // ACC-02 (#323): Enroll vraca rezultat umesto izuzetka.
        var enrolled = CourseMember.Enroll(DemoStore.Course, DemoStore.Ana, MemberRole.Student,
            DemoStore.Admin, DateTimeOffset.UtcNow);
        Assert.That(enrolled.IsSuccess, Is.True);
        var enrollment = enrolled.Value!;
        db.CourseMembers.Add(enrollment);
        await db.SaveChangesAsync();

        var (owner, _) = await Login(DemoStore.Ana);
        using var initialRead = await owner.GetAsync(AttemptPath());
        Assert.That(initialRead.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var update = await owner.PutAsJsonAsync(AttemptPath() + "/answer", new UpdateDraftRequest("Member draft", 1));
        Assert.That(update.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(factory.Attempts.Writes, Is.EqualTo(1));

        Assert.That(enrollment.Leave(DemoStore.Admin, DateTimeOffset.UtcNow).IsSuccess, Is.True);
        await db.SaveChangesAsync();

        using var session = await owner.GetAsync("/api/auth/me");
        Assert.That(session.StatusCode, Is.EqualTo(HttpStatusCode.OK), "The original session must still be authenticated.");

        using var deniedRead = await owner.GetAsync(AttemptPath());
        using var deniedWrite = await owner.PutAsJsonAsync(AttemptPath() + "/answer", new UpdateDraftRequest("After leaving", 2));
        Assert.That(deniedRead.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(deniedWrite.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(factory.Attempts.DraftWriteRequests, Is.EqualTo(1), "The denied update must not reach ATT.");
    }
}
