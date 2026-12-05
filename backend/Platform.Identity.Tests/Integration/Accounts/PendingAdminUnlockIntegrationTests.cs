using System.Net;
using System.Text.Json;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Accounts;

[TestFixture]
[Category("IDN-05")]
[NonParallelizable]
public sealed class PendingAdminUnlockIntegrationTests : IntegrationTestBase
{
    [Test]
    public async Task Unlock_AdminWithMfaPendingSession_Returns401_AndPreservesLockoutWithoutUnlockAudit()
    {
        // Arrange: this administrator is recognised by the real host; only MFA completion is missing.
        var admin = await UserTestData.AddAdministratorAsync(Factory,
            Guid.Parse("11111111-1111-1111-1111-111111111111"), "pending-admin@example.com");
        var student = await UserTestData.AddAsync(Factory, "locked-student@example.com", "Password123!");
        await UserTestData.LockAsync(Factory, student.Id, failedLogins: 2);
        var before = (await UserTestData.GetAsync(Factory, student.Id))!;
        var pending = await SessionTestData.CreateAsync(Factory, admin.Id, AuthLevel.MfaPending);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/admin/accounts/{student.Id}/unlock");
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={pending.RawToken}");

        // Act
        using var response = await Client.SendAsync(request);

        // Assert: the Access layer gives ProblemDetails, rather than invoking the unlock handler.
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var after = (await UserTestData.GetAsync(Factory, student.Id))!;
        var session = (await SessionTestData.GetAsync(Factory, pending.Session.Id))!;
        var audit = await AuditTestData.RowsAsync(student.Id, AuditEventTypes.AccountUnlocked);
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
            Assert.That(body.RootElement.GetProperty("status").GetInt32(), Is.EqualTo(401));
            Assert.That(body.RootElement.GetProperty("title").GetString(), Is.EqualTo("Unauthorized"));
            Assert.That(body.RootElement.GetProperty("correlationId").GetString(), Is.Not.Empty);
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(after.LockoutEnd, Is.EqualTo(before.LockoutEnd));
            Assert.That(after.FailedLoginCount, Is.EqualTo(before.FailedLoginCount));
            Assert.That(after.Status, Is.EqualTo(before.Status));
            Assert.That(session.AuthLevel, Is.EqualTo(AuthLevel.MfaPending));
            Assert.That(audit, Is.Empty);
        });
    }
}
