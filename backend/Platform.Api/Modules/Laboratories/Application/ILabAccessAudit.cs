namespace Platform.Api.Modules.Laboratories.Application;

// LAB-03 (KT2): odbijen pristup laboratoriji upisuje se i u centralni audit (AUD-01).
// Upis nikad ne menja odgovor korisniku; neuspeh upisa je samo tehnicki alarm u logu.
public interface ILabAccessAudit
{
    // action = laboratory.create / laboratory.read / laboratory.rename,
    // reasonCode = stabilan kod iz LabCoursePolicy / LabOpenPolicy / LabRenamePolicy.
    Task RecordDeniedAsync(string action, Guid courseId, string reasonCode);
}
