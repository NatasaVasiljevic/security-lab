using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Audit.Contracts;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;

namespace Platform.LabVisibility.Infrastructure.Auditing;

// KT2: trajni audit kroz AUD modul (tim 12), umesto zapisa u aplikacioni log.
// Singleton, kao CentralAccessAuditWriter: ITrustedAuditWriter je scoped, pa se uzima iz novog scope-a.
// Ako AUD ne sačuva zapis, ishod naše radnje se ne menja (odbijanje ostaje odbijanje),
// ali se diže tehnički alarm bez sadržaja (CONTRACTS.md, obaveze proizvođača 2 i 3).
public sealed class AuditWriterLabVisibilityAudit(
    IServiceScopeFactory scopes,
    ILabPublicContentReader labs,
    ILogger<AuditWriterLabVisibilityAudit> logger) : ILabVisibilityAudit
{
    public static readonly EventId AuditLost = new(6201, "LabVisibilityAuditLost");
    public static readonly EventId StudentViewServed = new(6202, "LabVisibilityStudentViewServed");

    // Sopstveni rok za ceo upis (kurs + AUD), nezavisan od klijenta (S11-04, tačka 5).
    // Spor ili zaglavljen AUD ne sme da zaustavi prikaz laboratorije ni čitanje ključa.
    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(1);

    // ILabVisibilityAudit: pozivalac ne menja ishod svoje radnje zbog audita (odbijanje ostaje odbijanje),
    // pa rezultat ne vraća; gubitak zapisa je alarm u logu.
    public async ValueTask WriteAsync(LabVisibilityAuditEvent auditEvent, CancellationToken cancellationToken = default) =>
        await RecordAsync(auditEvent, cancellationToken);

    // #323: isti upis, ali sa jasnim ishodom. Ok: zapis je u AUD-u ili, za uspešan studentski prikaz, u logu.
    // Failure: audit.unknown_action ili audit.unavailable (rok, odbijen zapis, greška AUD modula).
    // Izuzetak AUD modula hvata se samo ovde, na granici modula, i postaje rezultat.
    public async ValueTask<LabVisibilityResult> RecordAsync(
        LabVisibilityAuditEvent auditEvent,
        CancellationToken cancellationToken = default)
    {
        var context = LabVisibilityAuditMapping.ToContext(auditEvent);

        // Obim trajnog zapisa: uspešan studentski prikaz je najčešći, normalan zahtev bez bezbednosne
        // vrednosti, pa ide samo u aplikacioni log. Odbijanja, greške, pregled i ključ idu u AUD.
        if (LabVisibilityAuditMapping.IsSuccessfulStudentView(auditEvent))
        {
            logger.LogInformation(
                StudentViewServed,
                "LabVisibility student view served. Lab: {LabId}, CorrelationId: {CorrelationId}",
                auditEvent.LabId,
                context.CorrelationId);
            return LabVisibilityResult.Ok;
        }

        // Radnja je već izvršena: otkazan HTTP zahtev ne sme da izgubi zapis (obaveza 3),
        // zato se koristi sopstveni rok, a ne token klijenta.
        using var timeout = new CancellationTokenSource(WriteTimeout);

        LabVisibilityResult<AuditWriteResult> written;
        try
        {
            // WaitAsync štiti i od writer-a koji ignoriše token.
            written = await WriteDurableAsync(auditEvent, context, timeout.Token)
                .AsTask()
                .WaitAsync(WriteTimeout, CancellationToken.None);
        }
        catch (Exception exception) when (exception is TimeoutException || timeout.IsCancellationRequested)
        {
            return Lost("Timeout", auditEvent, context.CorrelationId);
        }
        catch (Exception)
        {
            // Tehnička greška zavisnosti (AUD, baza). Tekst izuzetka se ne ispisuje:
            // provajder može da u njega stavi osetljiv podatak.
            return Lost("Exception", auditEvent, context.CorrelationId);
        }

        return written.Match(
            result => result.IsRecorded
                ? LabVisibilityResult.Ok
                : Lost($"{result.Status}/{result.RejectionCode}", auditEvent, context.CorrelationId),
            code => code == LabVisibilityErrorCodes.UnknownAuditAction
                // Nepoznata radnja ne ide u AUD; alarm ne ispisuje njen tekst.
                ? Lost("UnknownAction", auditEvent, context.CorrelationId, code)
                : Lost(code, auditEvent, context.CorrelationId));
    }

    private async ValueTask<LabVisibilityResult<AuditWriteResult>> WriteDurableAsync(
        LabVisibilityAuditEvent auditEvent,
        AuditContext context,
        CancellationToken cancellationToken)
    {
        // Nepoznata radnja se odbija pre čitanja kursa i pre AUD-a.
        if (!LabVisibilityAuditMapping.IsKnownAction(auditEvent.Action))
            return new LabVisibilityResult<AuditWriteResult>.Failure(LabVisibilityErrorCodes.UnknownAuditAction);

        // Kurs iz pouzdanog izvora: isti kurs po kom se proverava članstvo, nikad iz zahteva.
        // Nepoznata laboratorija (npr. anonimno odbijanje za nepostojeći ID) ostaje bez kursa.
        var content = await labs.GetAsync(auditEvent.LabId, cancellationToken);
        var draft = LabVisibilityAuditMapping.ToDraft(auditEvent, content?.CourseId);
        if (draft is not LabVisibilityResult<AuditEventDraft>.Success success)
            return new LabVisibilityResult<AuditWriteResult>.Failure(LabVisibilityErrorCodes.UnknownAuditAction);

        await using var scope = scopes.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<ITrustedAuditWriter>();
        var result = await writer.WriteAsync(success.Value, context, cancellationToken);
        return new LabVisibilityResult<AuditWriteResult>.Success(result);
    }

    // Samo radnja, laboratorija, status i correlation ID. Nikad sadržaj, ključ ni odgovor.
    private LabVisibilityResult Lost(
        string status,
        LabVisibilityAuditEvent auditEvent,
        string correlationId,
        string code = LabVisibilityErrorCodes.AuditUnavailable)
    {
        logger.LogError(
            AuditLost,
            "LabVisibility audit was not saved. Action: {Action}, Lab: {LabId}, Status: {Status}, CorrelationId: {CorrelationId}",
            LabVisibilityAuditMapping.IsKnownAction(auditEvent.Action) ? auditEvent.Action : "unknown",
            auditEvent.LabId,
            status,
            correlationId);
        return new LabVisibilityResult.Failure(code);
    }
}
