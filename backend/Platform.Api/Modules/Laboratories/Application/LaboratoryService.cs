using Platform.Api.Modules.Laboratories.Domain;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;

namespace Platform.Api.Modules.Laboratories.Application;

public enum LabResultStatus
{
    Ok,
    InvalidTitle,
    InvalidCourse,
    Forbidden,
    NotFound,
    Unauthenticated,
    StorageFailed
}

public sealed record LabResult(LabResultStatus Status, Laboratory? Laboratory = null)
{
    public static LabResult Ok(Laboratory laboratory) => new(LabResultStatus.Ok, laboratory);
    public static readonly LabResult InvalidTitle = new(LabResultStatus.InvalidTitle);
    public static readonly LabResult InvalidCourse = new(LabResultStatus.InvalidCourse);
    public static readonly LabResult Forbidden = new(LabResultStatus.Forbidden);
    public static readonly LabResult NotFound = new(LabResultStatus.NotFound);
    public static readonly LabResult Unauthenticated = new(LabResultStatus.Unauthenticated);
    public static readonly LabResult StorageFailed = new(LabResultStatus.StorageFailed);
}

// LAB-01 slucajevi upotrebe: kreiranje, citanje i preimenovanje laboratorije.
//
// Poziva se tek posle AccessCheckFilter-a (uloga i poznata radnja). Ovde se dodatno proverava
// vlasnistvo nad konkretnom laboratorijom: nastavnik vidi i menja samo laboratorije koje je
// sam kreirao. Tudja laboratorija se prikazuje kao nepostojeca (404), da odgovor ne otkrije
// da postoji. Siri pristup (kurs, saradnici) dolazi sa LAB-03 / ACC integracijom.
//
// LAB-03: laboratorija se pravi samo na kursu na kome je pozivalac nastavnik (ICourseMembership).
// LAB-03 (KT2): objavljenost za studenta dolazi iz ILabPublicContentReader (isti izvor kao katalog).
// LAB-03 (KT2): odbijanja po LAB-03 pravilima idu i u centralni audit (ILabAccessAudit); odgovor se ne menja.
public sealed class LaboratoryService(
    ILaboratoryRepository repository,
    ICourseMembership courseMembership,
    TimeProvider timeProvider,
    ILogger<LaboratoryService> logger,
    ILabPublicContentReader publicContent,
    ILabAccessAudit accessAudit,
    ILaboratoryMutationAudit mutationAudit)
{
    public async Task<LabResult> CreateAsync(
        Guid? courseId, string? title, IIdentityContext caller, CancellationToken cancellationToken)
    {
        // Autor dolazi iskljucivo iz serverskog identiteta, nikad iz tela zahteva.
        Guid? creatorId = CallerId.From(caller);
        if (creatorId is null)
        {
            return await FinishMutationAsync(LabActions.Create, LabResult.Unauthenticated, courseId);
        }

        // Laboratorija ne postoji van kursa.
        if (courseId is null || courseId == Guid.Empty)
        {
            return await FinishMutationAsync(LabActions.Create, LabResult.InvalidCourse);
        }

        // Kurs bira klijent, zato server proverava ulogu bas na tom kursu.
        // Provera je pre provere naslova: ko nije nastavnik ne dobija ni povratnu informaciju o naslovu.
        CourseRole role = await courseMembership.GetRoleAsync(courseId.Value, creatorId.Value, cancellationToken);
        LabCourseDecision decision = LabCoursePolicy.DecideCreate(role);
        if (!decision.Allowed)
        {
            // Razlog ide samo u serverski log; klijent dobija isti odgovor za nepostojeci i tudji kurs.
            logger.LogWarning(
                "Laboratory create denied: action={Action} courseId={CourseId} by={CallerId} reason={Reason}",
                LabActions.Create, courseId.Value, creatorId.Value, decision.Code);
            await accessAudit.RecordDeniedAsync(LabActions.Create, courseId.Value, decision.Code);
            return await FinishMutationAsync(LabActions.Create, LabResult.Forbidden, courseId);
        }

        if (!IsAcceptableTitle(title))
        {
            return await FinishMutationAsync(LabActions.Create, LabResult.InvalidTitle, courseId);
        }

        LaboratoryResult created = Laboratory.Create(courseId.Value, title, creatorId.Value, timeProvider);
        if (!created.IsSuccess)
        {
            LabResult failure = created.Error is LaboratoryError.EmptyTitle or LaboratoryError.TitleTooLong
                ? LabResult.InvalidTitle : LabResult.StorageFailed;
            return await FinishMutationAsync(LabActions.Create, failure, courseId);
        }
        Laboratory laboratory = created.Laboratory;

        RepositoryResult added = await repository.AddAsync(laboratory, cancellationToken);
        if (!added.IsSuccess)
        {
            // Skladiste nije sacuvalo laboratoriju (npr. isti Id vec postoji); klijent ne dobija detalje.
            logger.LogWarning(
                "Laboratory create not stored: laboratoryId={LaboratoryId} status={Status}",
                laboratory.Id, added.Status);
            // Generated ID is not an existing resource until the repository accepts it.
            return await FinishMutationAsync(LabActions.Create, LabResult.StorageFailed, courseId);
        }

        logger.LogInformation(
            "Laboratory created: action={Action} laboratoryId={LaboratoryId} courseId={CourseId} createdBy={CreatedBy} reason={Reason}",
            LabActions.Create, laboratory.Id, laboratory.CourseId, laboratory.CreatedBy, decision.Code);

        return await FinishMutationAsync(LabActions.Create, LabResult.Ok(laboratory));
    }

    public async Task<LabResult> GetAsync(
        Guid id, IIdentityContext caller, CancellationToken cancellationToken)
    {
        Guid? callerId = CallerId.From(caller);
        if (callerId is null)
        {
            return LabResult.Unauthenticated;
        }

        Laboratory? laboratory = await repository.GetByIdAsync(id, cancellationToken);
        if (laboratory is null)
        {
            return LabResult.NotFound;
        }

        // LAB-03: kurs se uzima iz sacuvane laboratorije; za laboratoriju bez kursa clanstvo se ne pita.
        CourseRole role = laboratory.CourseId == Guid.Empty
            ? CourseRole.None
            : await courseMembership.GetRoleAsync(laboratory.CourseId, callerId.Value, cancellationToken);

        // Objavljenost se pita samo za studenta kursa; nastavniku i ostalima nije potrebna.
        bool isPublished = role == CourseRole.Student
            && await IsPublishedAsync(laboratory, cancellationToken);

        LabOpenDecision decision = LabOpenPolicy.DecideOpen(
            laboratory.CourseId, role, isCreator: laboratory.CreatedBy == callerId.Value, isPublished);
        if (!decision.Allowed)
        {
            // Isti NotFound kao za nepostojecu laboratoriju; razlog ide samo u serverski log.
            logger.LogWarning(
                "Laboratory open denied: action={Action} laboratoryId={LaboratoryId} courseId={CourseId} by={CallerId} reason={Reason}",
                LabActions.Read, laboratory.Id, laboratory.CourseId, callerId.Value, decision.Code);
            await accessAudit.RecordDeniedAsync(LabActions.Read, laboratory.CourseId, decision.Code);
            return LabResult.NotFound;
        }

        return LabResult.Ok(laboratory);
    }

    public async Task<LabResult> RenameAsync(
        Guid id, string? title, IIdentityContext caller, CancellationToken cancellationToken)
    {
        Guid? callerId = CallerId.From(caller);
        if (callerId is null)
        {
            return await FinishMutationAsync(LabActions.Rename, LabResult.Unauthenticated, laboratoryId: id);
        }

        Laboratory? laboratory = await repository.GetByIdAsync(id, cancellationToken);
        if (laboratory is null)
        {
            return await FinishMutationAsync(LabActions.Rename, LabResult.NotFound, laboratoryId: id);
        }

        // LAB-03 (KT2): kurs se uzima iz sacuvane laboratorije; za laboratoriju bez kursa clanstvo se ne pita.
        CourseRole role = laboratory.CourseId == Guid.Empty
            ? CourseRole.None
            : await courseMembership.GetRoleAsync(laboratory.CourseId, callerId.Value, cancellationToken);

        LabRenameDecision decision = LabRenamePolicy.DecideRename(
            laboratory.CourseId, role, isCreator: laboratory.CreatedBy == callerId.Value);
        if (!decision.Allowed)
        {
            // Isti NotFound kao za nepostojecu laboratoriju; razlog ide samo u serverski log.
            logger.LogWarning(
                "Laboratory rename denied: action={Action} laboratoryId={LaboratoryId} courseId={CourseId} by={CallerId} reason={Reason}",
                LabActions.Rename, laboratory.Id, laboratory.CourseId, callerId.Value, decision.Code);
            await accessAudit.RecordDeniedAsync(LabActions.Rename, laboratory.CourseId, decision.Code);
            return await FinishMutationAsync(LabActions.Rename, LabResult.NotFound, laboratory.CourseId, id, denied: true);
        }

        // Validacija naslova tek posle provere pristupa: ko nema pravo, ne dobija ni gresku validacije.
        if (!IsAcceptableTitle(title))
        {
            return await FinishMutationAsync(LabActions.Rename, LabResult.InvalidTitle, laboratory.CourseId, id);
        }

        LaboratoryResult renamed = laboratory.Rename(title);
        if (!renamed.IsSuccess)
        {
            return await FinishMutationAsync(LabActions.Rename, LabResult.InvalidTitle, laboratory.CourseId, id);
        }

        RepositoryResult updated = await repository.UpdateAsync(laboratory, cancellationToken);
        if (!updated.IsSuccess)
        {
            // Obrisana izmedju citanja i upisa.
            return await FinishMutationAsync(LabActions.Rename, LabResult.NotFound, laboratory.CourseId, id);
        }

        logger.LogInformation(
            "Laboratory renamed: laboratoryId={LaboratoryId} by={CallerId}",
            laboratory.Id, callerId.Value);

        return await FinishMutationAsync(LabActions.Rename, LabResult.Ok(laboratory));
    }

    private async Task<LabResult> FinishMutationAsync(
        string action, LabResult result, Guid? courseId = null, Guid? laboratoryId = null, bool denied = false)
    {
        LaboratoryMutationOutcome outcome = result.Status == LabResultStatus.Ok
            ? LaboratoryMutationOutcome.Success
            : denied || result.Status is LabResultStatus.Forbidden or LabResultStatus.Unauthenticated
                ? LaboratoryMutationOutcome.Denied : LaboratoryMutationOutcome.Failure;
        string? reason = outcome == LaboratoryMutationOutcome.Success ? null
            : outcome == LaboratoryMutationOutcome.Denied
                ? result.Status == LabResultStatus.Unauthenticated ? "unauthenticated" : "access_denied"
                : result.Status switch
                {
                    LabResultStatus.InvalidTitle => "invalid_title",
                    LabResultStatus.InvalidCourse => "invalid_course",
                    LabResultStatus.NotFound => "not_found",
                    _ => "storage_failed"
                };
        await mutationAudit.RecordAsync(new LaboratoryMutation(action, outcome,
            result.Laboratory?.CourseId ?? courseId, result.Laboratory?.Id ?? laboratoryId, reason));
        return result;
    }

    // Brza provera pre domena; konacno pravilo (obavezan, najvise 200 znakova) je u Laboratory.
    private static bool IsAcceptableTitle(string? title) =>
        !string.IsNullOrWhiteSpace(title) && title.Trim().Length <= Laboratory.MaxTitleLength;

    // Objavljena = laboratorija nije arhivirana, a javni sadrzaj postoji, odnosi se na ISTU laboratoriju,
    // stanje je Published i pripada ISTOM kursu (isto kao provera u CompetencyLinkService, PRG-04).
    private async Task<bool> IsPublishedAsync(Laboratory laboratory, CancellationToken cancellationToken)
    {
        if (laboratory.Status == LabStatus.Archived)
        {
            return false;
        }

        LabPublicContent? content = await publicContent.GetAsync(laboratory.Id, cancellationToken);

        return content is not null
            && content.LabId == laboratory.Id
            && content.State == LabVisibilityState.Published
            && content.CourseId == laboratory.CourseId;
    }
}
