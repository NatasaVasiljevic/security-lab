using Platform.LabVisibility.Domain;

namespace Platform.LabVisibility.Contracts;

// Sme da ga koristi samo EvaluatorKeyReader. Kontroleri ga nikad ne dobijaju.
public interface IEvaluatorKeyStore
{
    ValueTask<EvaluatorKey?> GetAsync(Guid labId, CancellationToken cancellationToken = default);

    // #323 i T27: upis vraća rezultat umesto izuzetka. Failure(lab.not_found) ako laboratorija ne postoji,
    // Failure(lab.state_changed) ako laboratorija u trenutku upisa više nije Draft.
    ValueTask<LabVisibilityResult> SaveAsync(EvaluatorKey key, CancellationToken cancellationToken = default);
}
