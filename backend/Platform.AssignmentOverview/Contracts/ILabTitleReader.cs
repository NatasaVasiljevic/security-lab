namespace Platform.AssignmentOverview.Contracts;

// ASN-07: nazivi laboratorija za listu dodela, da student zna koju vežbu prvo treba da uradi.
// Naziv je samo za prikaz: revizija bez naziva se izostavlja, a lista i dalje radi (bez izuzetaka).
public interface ILabTitleReader
{
    ValueTask<IReadOnlyDictionary<string, string>> GetTitlesAsync(
        IReadOnlyCollection<string> labRevisionIds,
        CancellationToken cancellationToken = default);
}
