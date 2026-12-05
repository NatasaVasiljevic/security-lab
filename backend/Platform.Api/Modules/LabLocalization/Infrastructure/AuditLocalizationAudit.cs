using Microsoft.EntityFrameworkCore;
using Platform.Audit.Contracts;
using Platform.LabLocalization.Application;
using Platform.Laboratories.Infrastructure.Persistence;
// Unutar ovog namespace-a ime LabLocalization označava namespace, ne domensku klasu.
using LabTranslation = Platform.LabLocalization.Domain.LabLocalization;

namespace Platform.Api.Modules.LabLocalization.Infrastructure;

// LAB-07: uspešno sačuvan prevod ide u centralni audit kao laboratory.translation.added (spec 2.1, privilegovana radnja).
// Zapis nosi samo identifikatore i kod jezika, nikad tekst prevoda. Aktera, UTC vreme i korelaciju dodaje
// IAuditWriter iz serverske sesije. Kurs se čita iz REV revizije, ne iz zahteva.
public sealed class AuditLocalizationAudit(
    IAuditWriter writer,
    IDbContextFactory<LaboratoriesDbContext> revisions,
    ILogger<AuditLocalizationAudit> logger) : ILocalizationAudit
{
    public async Task TranslationAddedAsync(Guid labId, LabTranslation translation)
    {
        // Prevod je već sačuvan: prekid HTTP zahteva ne sme da otkaže zapis (isto kao LAB-01 audit).
        var ct = CancellationToken.None;
        Guid courseId;
        try
        {
            await using var db = await revisions.CreateDbContextAsync(ct);
            courseId = await db.LabRevisions.AsNoTracking()
                .Where(revision => revision.Id == translation.RevisionId)
                .Select(revision => revision.CourseId)
                .SingleOrDefaultAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning("LAB-07 translation audit not recorded: course lookup failed ({ErrorType}).", ex.GetType().Name);
            return;
        }

        if (courseId == Guid.Empty)
        {
            logger.LogWarning("LAB-07 translation audit not recorded: the revision has no course.");
            return;
        }

        var draft = new AuditEventDraft(
            AuditEventTypes.LaboratoryTranslationAdded,
            AuditOutcome.Success,
            CourseId: courseId,
            Resource: new AuditResourceRef(AuditResourceTypes.Revision, translation.RevisionId.ToString("D")),
            Details: new Dictionary<string, string>
            {
                ["laboratoryId"] = labId.ToString("D"),
                ["language"] = translation.Language == Platform.LabLocalization.Domain.LabLanguage.En ? "en" : "sr"
            });

        // Neuspeh audita ne poništava sačuvan prevod i ne ponavlja upis; prijavljuje se tehničkim upozorenjem.
        AuditWriteResult result = await writer.WriteAsync(draft, ct);
        if (!result.IsRecorded)
            logger.LogWarning("LAB-07 translation audit not recorded: status={Status} rejection={Rejection}",
                result.Status, result.RejectionCode);
    }
}
