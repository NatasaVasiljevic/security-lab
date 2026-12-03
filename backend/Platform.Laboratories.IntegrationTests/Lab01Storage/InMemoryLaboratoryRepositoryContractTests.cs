using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Infrastructure;

namespace Platform.Laboratories.IntegrationTests.Lab01Storage;

// LAB-01 (KT2): ugovor nad skladistem u memoriji.
// Memorija nema "ponovno otvaranje", pa je novi pristup isti objekat.
[TestFixture, Category("LAB-01")]
public sealed class InMemoryLaboratoryRepositoryContractTests : LaboratoryRepositoryContract
{
    private InMemoryLaboratoryRepository _repository = null!;

    protected override ILaboratoryRepository CreateRepository()
    {
        _repository = new InMemoryLaboratoryRepository();
        return _repository;
    }

    protected override ILaboratoryRepository Reopen() => _repository;
}
