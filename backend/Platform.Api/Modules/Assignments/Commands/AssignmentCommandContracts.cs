// ASN-04 / ASN-06 TIM 15 (member 5: audit and API)
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Platform.Assignments.Domain.Models;

namespace Platform.Api.Modules.Assignments.Commands;

// ASN-04: answer to a started (or replayed, ATT-01) attempt.
public sealed record StartAttemptResponse(Guid AttemptId, Guid AssignmentId);

// ASN-06: request body. The actor and the course are never part of it: the actor comes from the session and
// the course from the stored assignment. Unknown fields (actorId, courseId, role ...) are rejected.
public sealed record ExtendDeadlineRequest(string? StudentId, string? NewDueAtUtc);

// ASN-06: answer after a successful extension. The extending user is the caller and is not echoed back.
public sealed record ExtendDeadlineResponse(
    Guid AssignmentId,
    string StudentId,
    DateTimeOffset DueAtUtc,
    DateTimeOffset PreviousDueAtUtc,
    DateTimeOffset ExtendedAtUtc)
{
    public static ExtendDeadlineResponse From(StudentDeadlineOverride value) => new(
        value.AssignmentId,
        value.StudentId,
        value.DueAtUtc,
        value.PreviousDueAtUtc,
        value.ExtendedAtUtc);
}

// Stable error code, no internal detail, no stack trace, no reason why access was refused.
public sealed record AssignmentCommandError(string Code);

public static class AssignmentCommandErrorCodes
{
    public const string InvalidInput = "invalid_input";
    public const string AccessDenied = "access_denied";
    public const string AttemptLimitReached = "attempt_limit_reached";
    public const string AssignmentUnavailable = "assignment_unavailable";
    public const string PrerequisiteNotMet = "prerequisite_not_met";
    public const string InvalidStudent = "invalid_student";
    public const string InvalidDeadline = "invalid_deadline";
    public const string ExtensionRejected = "extension_rejected";
    public const string ServiceUnavailable = "assignments_unavailable";
    public const string Unauthenticated = "unauthenticated";
}

public static partial class AssignmentCommandInput
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const int MaxBodyBytes = 4096;

    private static readonly JsonSerializerOptions StrictJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 4,
    };

    // OPS-09: the deadline carries an explicit zone (Z or +hh:mm), so the browser clock and zone never decide it.
    [GeneratedRegex(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex ZonedTimestamp();

    // ATT-01: one non-empty GUID per start request. The same key returns the same attempt.
    public static bool TryReadIdempotencyKey(IHeaderDictionary headers, out Guid key)
    {
        key = Guid.Empty;
        var values = headers[IdempotencyKeyHeader];
        return values.Count == 1
            && Guid.TryParse(values[0], out key)
            && key != Guid.Empty;
    }

    public static bool TryParseDeadline(string? value, out DateTimeOffset deadline)
    {
        deadline = default;
        return value is not null
            && value.Length <= 40
            && ZonedTimestamp().IsMatch(value)
            && DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal,
                out deadline);
    }

    /// <summary>
    /// Reads a small JSON body: application/json, at most <see cref="MaxBodyBytes"/>, known fields only.
    /// Returns null for anything else, so malformed input never reaches the use case.
    /// </summary>
    public static async ValueTask<ExtendDeadlineRequest?> TryReadExtendRequestAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ContentType is null ||
            !request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ||
            request.ContentLength is > MaxBodyBytes)
        {
            return null;
        }

        var buffer = new byte[MaxBodyBytes + 1];
        var total = 0;
        int read;
        while ((read = await request.Body.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken)) > 0)
        {
            total += read;
            if (total > MaxBodyBytes)
            {
                return null;
            }
        }

        if (total == 0)
        {
            return null;
        }

        try
        {
            using var json = new MemoryStream(buffer, 0, total, writable: false);
            return JsonSerializer.Deserialize<ExtendDeadlineRequest>(json, StrictJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
