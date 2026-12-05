namespace Platform.LabLocalization.Application;

// Inside the namespace: otherwise "LabLocalization" would mean the namespace Platform.LabLocalization, not the class.
using Platform.LabLocalization.Domain;

/// <summary>
/// Records the outcome of a privileged LAB-07 change (specification 2.1). Only a stored translation is recorded:
/// a refusal is already recorded as access.denied by the access check, and a validation error or conflict
/// changes nothing. The record carries identifiers and the language, never the translated text. The actor,
/// time and correlation come from the server's audit context, not from the caller.
/// </summary>
public interface ILocalizationAudit
{
    /// <summary>Called after the translation is stored. It must not fail the operation that already succeeded.</summary>
    Task TranslationAddedAsync(Guid labId, LabLocalization translation);
}
