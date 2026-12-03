namespace Platform.Api.Modules.Laboratories.Domain;

// Minimalna revizija laboratorije (LAB-01): pokazuje da ID laboratorije
// ostaje isti kroz revizije. Objava sa snapshot-om definicije je REV-01.
//
// Pravi se samo kroz Create, koji proverava pravila i vraca LabRevisionResult,
// pa neispravna revizija ne moze da postoji.
public sealed class LabRevision
{
    public Guid Id { get; }
    public Guid LaboratoryId { get; }
    public int Number { get; }

    private LabRevision(Guid id, Guid laboratoryId, int number)
    {
        Id = id;
        LaboratoryId = laboratoryId;
        Number = number;
    }

    // Nova revizija: ID dodeljuje server.
    public static LabRevisionResult Create(Guid laboratoryId, int number) =>
        Create(Guid.NewGuid(), laboratoryId, number);

    // Rekonstrukcija postojece revizije na serveru (npr. iz baze), uz iste provere.
    public static LabRevisionResult Create(Guid id, Guid laboratoryId, int number)
    {
        if (id == Guid.Empty)
        {
            return LabRevisionResult.Failure(LabRevisionError.EmptyId);
        }

        if (laboratoryId == Guid.Empty)
        {
            return LabRevisionResult.Failure(LabRevisionError.EmptyLaboratoryId);
        }

        if (number < 1)
        {
            return LabRevisionResult.Failure(LabRevisionError.NumberBelowOne);
        }

        return LabRevisionResult.Success(new LabRevision(id, laboratoryId, number));
    }
}
