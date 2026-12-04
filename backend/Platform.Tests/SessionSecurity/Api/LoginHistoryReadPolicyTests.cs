using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.SessionSecurity.LoginHistory;
using Platform.Api.Security.IdentityAccess;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.Api;

[TestFixture]
public sealed class LoginHistoryReadPolicyTests
{
    private const string CorrelationId = "corr-1";
    private const string ActiveUser = "a1a1a1a1-0000-0000-0000-000000000001";

    private readonly LoginHistoryReadPolicy _policy = new();

    [Test]
    public async Task EvaluateAsync_WhenActiveSubjectReadsOwnHistory_Allows()
    {
        var allowed = await _policy.EvaluateAsync(Request(new SubjectRef(ActiveUser, AccountState.Active)));

        Assert.That(allowed, Is.True);
    }

    [TestCase(IdentityAccessActions.SessionList)]
    [TestCase(IdentityAccessActions.SessionRevoke)]
    [TestCase(IdentityAccessActions.AccountStatusChange)]
    [TestCase("identity.loginhistory.write")]
    public async Task EvaluateAsync_WhenActionIsNotLoginHistoryRead_Denies(string action)
    {
        var request = new AccessRequest(new SubjectRef(ActiveUser, AccountState.Active), action, null, CorrelationId);

        var allowed = await _policy.EvaluateAsync(request);

        Assert.That(allowed, Is.False);
    }

    [Test]
    public async Task EvaluateAsync_WhenRequestNamesAResource_Denies()
    {
        var request = new AccessRequest(
            new SubjectRef(ActiveUser, AccountState.Active),
            LoginHistoryAccessActions.Read,
            new ResourceRef("account", "b2b2b2b2-0000-0000-0000-000000000002"),
            CorrelationId);

        var allowed = await _policy.EvaluateAsync(request);

        Assert.That(allowed, Is.False);
    }

    [TestCase(AccountState.Unknown)]
    [TestCase(AccountState.Blocked)]
    [TestCase(AccountState.Archived)]
    public async Task EvaluateAsync_WhenSubjectIsNotActive_Denies(AccountState state)
    {
        var allowed = await _policy.EvaluateAsync(Request(new SubjectRef(ActiveUser, state)));

        Assert.That(allowed, Is.False);
    }

    [Test]
    public async Task EvaluateAsync_WithoutSubject_Denies()
    {
        var allowed = await _policy.EvaluateAsync(Request(null));

        Assert.That(allowed, Is.False);
    }

    [TestCase("user-a")]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    [TestCase("")]
    public async Task EvaluateAsync_WhenSubjectIsNotANonEmptyGuid_Denies(string subjectId)
    {
        var allowed = await _policy.EvaluateAsync(Request(new SubjectRef(subjectId, AccountState.Active)));

        Assert.That(allowed, Is.False);
    }

    private static AccessRequest Request(SubjectRef? subject) =>
        new(subject, LoginHistoryAccessActions.Read, null, CorrelationId);
}
