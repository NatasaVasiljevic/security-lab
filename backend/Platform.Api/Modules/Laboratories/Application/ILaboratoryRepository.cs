using Platform.Api.Modules.Laboratories.Domain;

namespace Platform.Api.Modules.Laboratories.Application;

public interface ILaboratoryListing
{
    Task<IReadOnlyList<Laboratory>> ListAsync(CancellationToken cancellationToken = default);
}

public interface ILaboratoryLookup
{
    Task<Laboratory?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
}

// Skladiste laboratorija i njihovih revizija.
// KT1: InMemoryLaboratoryRepository, KT2: PostgreSQL implementacija istog ugovora.
// Provera prava se radi PRE poziva skladista (AccessCheckFilter / aplikacioni servis).
// Greske se ne bacaju: svaka operacija vraca RepositoryResult sa statusom.
public interface ILaboratoryRepository : ILaboratoryListing, ILaboratoryLookup
{
    // Cuva novu laboratoriju. Ne sme da pregazi postojecu sa istim ID-em.
    // Ok | DuplicateId | InvalidInput
    Task<RepositoryResult> AddAsync(Laboratory laboratory, CancellationToken cancellationToken = default);

    // Cuva izmenu postojece laboratorije (npr. posle Rename). ID se ne menja.
    // Ok | NotFound | InvalidInput
    Task<RepositoryResult> UpdateAsync(Laboratory laboratory, CancellationToken cancellationToken = default);

    // Dodaje novu reviziju; skladiste dodeljuje sledeci broj (1, 2, 3...).
    // Ok (sa revizijom) | NotFound
    Task<RepositoryResult<LabRevision>> AddRevisionAsync(Guid laboratoryId, CancellationToken cancellationToken = default);

    // Revizije laboratorije, poredjane po broju.
    // Ok (sa listom, moze biti prazna) | NotFound
    Task<RepositoryResult<IReadOnlyList<LabRevision>>> GetRevisionsAsync(Guid laboratoryId, CancellationToken cancellationToken = default);
}
