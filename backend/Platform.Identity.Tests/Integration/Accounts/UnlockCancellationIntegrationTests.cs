using System.Data.Common;
using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Platform.Audit.Contracts;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Accounts;

[TestFixture]
[Category("IDN-05")]
[NonParallelizable]
public sealed class UnlockCancellationIntegrationTests : IntegrationTestBase
{
    [TestCase(false, HttpStatusCode.Forbidden, "forbidden")]
    [TestCase(true, HttpStatusCode.ServiceUnavailable, "unavailable")]
    public async Task Unlock_AuditCanceledWithActiveRequest_ReturnsExpectedStatusAndPreservesLockout(
        bool serviceAllows, HttpStatusCode expectedStatus, string expectedCode)
    {
        // Arrange: real Access accepts the administrator; the service's second-line decision is explicit.
        var admin = await UserTestData.AddAdministratorAsync(Factory,
            Guid.Parse("11111111-1111-1111-1111-111111111111"), "cancel-admin@example.com");
        var student = await UserTestData.AddAsync(Factory, "cancel-locked@example.com", "Password123!");
        await UserTestData.LockAsync(Factory, student.Id, failedLogins: 2);
        var before = (await UserTestData.GetAsync(Factory, student.Id))!;
        var session = await SessionTestData.CreateAsync(Factory, admin.Id);
        using var dependency = new CancellationTokenSource();
        dependency.Cancel();
        using var caller = new CancellationTokenSource();
        CancellationToken? auditRequestToken = null;
        var audit = new Mock<ITransactionalAuditWriter>(MockBehavior.Strict);
        audit.Setup(x => x.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()))
            .Callback<AuditEventDraft, AuditContext, DbTransaction, CancellationToken>((_, _, _, token) =>
                auditRequestToken = token)
            .Returns(() => new ValueTask<AuditWriteResult>(Task.FromCanceled<AuditWriteResult>(dependency.Token)));
        using var host = HostWithCanceledAudit(audit.Object, serviceAllows);
        using var client = host.CreateCsrfClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/admin/accounts/{student.Id}/unlock");
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={session.RawToken}");

        // Act
        using var response = await client.SendAsync(request, caller.Token);

        // Assert
        var body = await response.Content.ReadAsStringAsync();
        var after = (await UserTestData.GetAsync(Factory, student.Id))!;
        var rows = await AuditTestData.RowsAsync(student.Id, AuditEventTypes.AccountUnlocked);
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(expectedStatus));
            Assert.That(body, Does.Contain($"\"code\":\"{expectedCode}\""));
            Assert.That(caller.IsCancellationRequested, Is.False);
            Assert.That(auditRequestToken, Is.Not.Null);
            Assert.That(auditRequestToken!.Value.IsCancellationRequested, Is.False);
            Assert.That(after.LockoutEnd, Is.EqualTo(before.LockoutEnd));
            Assert.That(after.FailedLoginCount, Is.EqualTo(before.FailedLoginCount));
            Assert.That(after.Status, Is.EqualTo(before.Status));
            Assert.That(rows, Is.Empty);
        });
        audit.Verify(x => x.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
            It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    private static WebApplicationFactory<Program> HostWithCanceledAudit(ITransactionalAuditWriter audit, bool serviceAllows) =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var decision = new Mock<IAccountAdministrationDecision>(MockBehavior.Strict);
            decision.Setup(x => x.CanUnlockAccount(It.IsAny<CallerIdentity>())).Returns(serviceAllows);
            services.RemoveAll<IAccountAdministrationDecision>();
            services.AddSingleton(decision.Object);
            services.RemoveAll<ITransactionalAuditWriter>();
            services.AddSingleton(audit);
        }));
}
