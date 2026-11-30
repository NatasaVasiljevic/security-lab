namespace Platform.LabVisibility.Contracts;

// Servisni subjekat sinhronizacije stanja objave (AUT-07-2). ApplyLabPublication ga koristi kad
// promenu ne pokreće korisnik (adapter ili događaj od AUT-01/REV). Nije GUID, pa ga korisnik ne može
// dobiti kroz IIdentityContext, isto kao EvaluatorPrincipal.
public static class PublicationSyncPrincipal
{
    public const string Id = "system:publication-sync";

    // ID servisnog aktera u trajnom auditu (AuditActorKind.Service traži GUID).
    public static readonly Guid ServiceActorId = Guid.Parse("e7a1a7e0-0000-4000-8000-000000000002");
}
