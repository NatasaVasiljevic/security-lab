using Platform.Identity.Tests.Helpers;
using Platform.Identity.Interfaces.Sessions;

namespace Platform.Identity.Tests.Integration.Persistence.Sessions;

/// <summary>
/// US-14 / IDN-07: <c>SessionManager.ListForUser</c> against the real identity.sessions table. The inactivity
/// rule (<c>Session.IsActiveAt</c>) cannot be translated to SQL, so this checks that the query still runs on
/// PostgreSQL and that a session past its activity timeout is left out of the list but not revoked.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("US-14")]
[Category("IDN-07")]
public sealed class SessionManagerListForUserTests : IntegrationTestBase
{
    private const string Password = "Password123!";

    [Test]
    public async Task ListForUser_SessionPastItsActivityTimeout_IsLeftOut_AndNotRevoked()
    {
        // Arrange
        // 46 minutes without a request is past the 45-minute activity timeout; 10 minutes is within it.
        var user = await UserTestData.AddAsync(Factory, "list-inactivity@example.com", Password);
        var inactive = await SessionTestData.CreateAsync(Factory, user.Id);
        var active = await SessionTestData.CreateAsync(Factory, user.Id);
        var now = DateTimeOffset.UtcNow;
        await SessionTestData.SetLastActivityAsync(Factory, inactive.Session.Id, now.AddMinutes(-46));
        await SessionTestData.SetLastActivityAsync(Factory, active.Session.Id, now.AddMinutes(-10));

        // Act
        var listed = await GetService<ISessionManager>().ListForUser(user.Id);

        // Assert
        Assert.That(listed.Select(session => session.Handle), Is.EqualTo(new[] { active.Session.SessionHandle }));
        Assert.That((await SessionTestData.GetAsync(Factory, inactive.Session.Id))!.RevokedAt, Is.Null);
    }
}
