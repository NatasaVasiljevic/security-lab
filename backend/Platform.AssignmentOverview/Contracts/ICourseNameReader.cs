namespace Platform.AssignmentOverview.Contracts;

// ASN-02: nazivi kurseva za listu dodela. Naziv je samo za prikaz: kurs koji nije pronađen ili nije
// dostupan pozivaocu se izostavlja iz rezultata, a lista i dalje radi (bez izuzetaka).
public interface ICourseNameReader
{
    ValueTask<IReadOnlyDictionary<string, string>> GetNamesAsync(
        IReadOnlyCollection<string> courseIds,
        CancellationToken cancellationToken = default);
}
