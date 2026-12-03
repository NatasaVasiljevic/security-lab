using Microsoft.Extensions.DependencyInjection;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Platform.Audit.Domain;

// IDN-22 TIM 09
namespace Platform.Identity.Tests.Helpers;

/// <summary>
/// IDN-22: synthetic <c>auth.login</c> events written through the host's real audit store, with its catalog
/// validation, into the audit schema of the shared test database. The test chooses the time, so a result does not
/// depend on the clock. Documentation addresses only.
/// </summary>
public static class LoginAuditTestData
{
    private const string CorrelationId = "corr-idn22-history";
    private const string FailureReason = "invalid_credentials";
    private const string SourceAddressDetail = "sourceAddress";
    private const string ReasonCodeDetail = "reasonCode";

    public static async Task AddLoginAsync(
        CustomWebApplicationFactory<Program> factory,
        Guid accountId,
        DateTimeOffset occurredAt,
        bool succeeded = true,
        string? sourceAddress = null,
        CancellationToken ct = default)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!succeeded)
            details[ReasonCodeDetail] = FailureReason;
        if (sourceAddress is not null)
            details[SourceAddressDetail] = sourceAddress;

        var created = AuditEvent.Create(Guid.NewGuid(), occurredAt,
            new AuditEventDraft(
                AuditEventTypes.AuthLogin,
                succeeded ? AuditOutcome.Success : AuditOutcome.Failure,
                Resource: new AuditResourceRef(AuditResourceTypes.Account, accountId.ToString()),
                Details: details.Count == 0 ? null : details),
            new AuditContext(AuditActor.ForUser(accountId), CorrelationId));
        Assert.That(created, Is.InstanceOf<AuditEventResult.Success>(), "The synthetic login event was refused.");
        var record = ((AuditEventResult.Success)created).Event;

        await using var scope = factory.Services.CreateAsyncScope();
        var status = await scope.ServiceProvider.GetRequiredService<IAuditEventStore>().AppendAsync(record, ct);
        Assert.That(status, Is.EqualTo(AuditAppendStatus.Appended), "The synthetic login event was not stored.");
    }
}
