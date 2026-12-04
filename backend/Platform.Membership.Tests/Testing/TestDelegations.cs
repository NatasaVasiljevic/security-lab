using Platform.Membership.Domain;

namespace Platform.Membership.Tests.Testing;

/// <summary>
/// ACC-07 (#323): CourseDelegation.Grant vraća MemberResult umesto izuzetka. Za pripremu testa treba
/// ispravna delegacija, pa neispravan probni ulaz odmah obara test (kao InMemoryMembershipStore.Seed).
/// </summary>
internal static class TestDelegations
{
    public static CourseDelegation Grant(
        Guid courseId,
        Guid granteeId,
        string action,
        Guid grantedBy,
        DateTimeOffset now,
        DateTimeOffset expiresAt)
    {
        var granted = CourseDelegation.Grant(courseId, granteeId, action, grantedBy, now, expiresAt);
        Assert.That(granted.IsSuccess, Is.True, $"Probna delegacija nije ispravna: {granted.Error}");
        return granted.Value!;
    }
}
