using Microsoft.Extensions.DependencyInjection;
using Platform.Access.Composition;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.LabVisibility.Application.EvaluatorKeys;
using Platform.LabVisibility.Composition;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.LabVisibility.Infrastructure.Publication;
using LabVisibilityCourseRole = Platform.LabVisibility.Contracts.CourseRole;

namespace Platform.Tests.LabVisibility;

// T27 + #323 (Antonić): SaveEvaluatorKey proverava da je laboratorija Draft, a skladište tu proveru ponavlja
// pod lock-om. Ako skladište vrati neuspeh (npr. objava je stigla između provere i upisa), use case ga prevodi
// u isti odgovor kao za objavljenu laboratoriju, bez izuzetka. Pravo zaključavanje proveravaju PostgreSQL testovi.
public class SaveEvaluatorKeyStateRaceTests
{
    private ServiceProvider provider = null!;
    private RefusingKeyStore store = null!;
    private Guid teacherId;

    [SetUp]
    public void SetUp()
    {
        store = new RefusingKeyStore();

        var services = new ServiceCollection();
        services.AddLabVisibility();
        services.AddLabVisibilityAccess();
        services.AddAccessControl();
        services.AddSingleton<IEvaluatorKeyStore>(store); // poslednja registracija pobeđuje
        provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var reader = provider.GetRequiredService<InMemoryLabPublicContentReader>();
        foreach (var (content, _) in LabVisibilityDemoSeed.Create())
        {
            reader.Save(content);
        }

        teacherId = Guid.NewGuid();
        provider.GetRequiredService<InMemoryCourseMembership>()
            .Set(LabVisibilityDemoSeed.DemoCourseId, teacherId, LabVisibilityCourseRole.Teacher);
        provider.GetRequiredService<StubLabPublicationSource>()
            .Set(new LabPublication(LabVisibilityDemoSeed.DraftLabId, Guid.NewGuid(), LabPublicationStatus.Draft, DateTimeOffset.UtcNow));
    }

    [TearDown]
    public async Task TearDown() => await provider.DisposeAsync();

    [Test]
    public async Task StoreReportsStateChanged_IsPublished()
    {
        store.Code = LabVisibilityErrorCodes.StateChanged;

        var result = await SaveAsync();

        Assert.That(store.Calls, Is.EqualTo(1), "Upis mora da stigne do skladišta, gde se stanje proverava pod lock-om.");
        Assert.That(result.Outcome, Is.EqualTo(SaveEvaluatorKeyOutcome.Published));
    }

    [Test]
    public async Task StoreReportsLabNotFound_IsNotFound()
    {
        store.Code = LabVisibilityErrorCodes.LabNotFound;

        var result = await SaveAsync();

        Assert.That(result.Outcome, Is.EqualTo(SaveEvaluatorKeyOutcome.NotFound));
    }

    private async Task<SaveEvaluatorKeyResult> SaveAsync()
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISaveEvaluatorKey>().ExecuteAsync(
            new SaveEvaluatorKeyCommand(LabVisibilityDemoSeed.DraftLabId, [new EvaluatorKeyAnswerInput("t1", "SHA-256")]),
            new SubjectRef(teacherId.ToString(), AccountState.Active),
            Guid.NewGuid().ToString("N"));
    }

    // Skladište koje odbija upis zadatim kodom, kao EfEvaluatorKeyStore kada pod lock-om vidi drugo stanje.
    private sealed class RefusingKeyStore : IEvaluatorKeyStore
    {
        public string Code { get; set; } = LabVisibilityErrorCodes.StateChanged;

        public int Calls { get; private set; }

        public ValueTask<EvaluatorKey?> GetAsync(Guid labId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<EvaluatorKey?>(null);

        public ValueTask<LabVisibilityResult> SaveAsync(EvaluatorKey key, CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult<LabVisibilityResult>(new LabVisibilityResult.Failure(Code));
        }
    }
}
