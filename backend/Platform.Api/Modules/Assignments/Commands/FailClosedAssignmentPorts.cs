// ASN-04 / ASN-06 TIM 15 (member 5: audit and API)
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Models;

namespace Platform.Api.Modules.Assignments.Commands;

// Host defaults for the ports that other members of Team 15 implement. They are registered with TryAdd, and a
// later registration of the real adapter replaces them (DI resolves the last registration), so they never compete
// with the real implementation. Until then every request is refused (deny by default, ACC-05) and nothing is kept
// in memory:
//   IStartAttemptAuthorization, IDeadlineExtensionAuthorization -> member 4 (authorization, IAccessDecision)
//   IAttemptStore, IDeadlineExtensionStore                       -> member 1 (database, migrations)

/// <summary>A port that the host has no implementation for yet. The API answers 503 without detail.</summary>
public sealed class AssignmentPortUnavailableException(string port)
    : Exception($"Assignment port '{port}' is not available.")
{
    public string Port { get; } = port;
}

public sealed class DenyAllStartAttemptAuthorization : IStartAttemptAuthorization
{
    public ValueTask<bool> CanStartAsync(
        string studentId,
        Guid assignmentId,
        string courseId,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(false);
}

public sealed class DenyAllDeadlineExtensionAuthorization : IDeadlineExtensionAuthorization
{
    public ValueTask<bool> CanExtendAsync(
        string actorId,
        Guid assignmentId,
        string courseId,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(false);
}

public sealed class UnavailableAttemptStore : IAttemptStore
{
    public ValueTask<Guid?> TryStartAsync(
        Guid assignmentId,
        string studentId,
        string publishedLabRevisionId,
        int maxAttempts,
        Guid requestId,
        CancellationToken cancellationToken = default) =>
        throw new AssignmentPortUnavailableException(nameof(IAttemptStore));
}

public sealed class UnavailableDeadlineExtensionStore : IDeadlineExtensionStore
{
    public ValueTask<StudentDeadlineOverride?> GetAsync(
        Guid assignmentId,
        string studentId,
        CancellationToken cancellationToken = default) =>
        throw new AssignmentPortUnavailableException(nameof(IDeadlineExtensionStore));

    // Expected failure as a value (Result pattern): nothing is stored. GetAsync still throws,
    // because a port that is not connected is an infrastructure fault, not a business outcome.
    public ValueTask<DeadlineSaveOutcome> SaveAsync(
        StudentDeadlineOverride deadlineOverride,
        DeadlineExtensionAuditEntry auditEntry,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(DeadlineSaveOutcome.Failed);
}
