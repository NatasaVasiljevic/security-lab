using Microsoft.Extensions.DependencyInjection;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.LabVisibility.Composition;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;

using LabVisibilityCourseRole = Platform.LabVisibility.Contracts.CourseRole;

namespace Platform.Tests.LabVisibility;

// #307: servisni subjekat evaluatora ima samo lab.key.read. Kroz centralnu odluku o pristupu
// (IAccessDecision, tim 3) dobija odbijanje za svaku drugu radnju modula, i za nacrt i za objavljenu
// laboratoriju, čak i kad je u članstvu kursa upisan kao nastavnik.
public class EvaluatorLeastPrivilegeTests
{
    private static readonly Guid CourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid DraftLabId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid PublishedLabId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
    private static readonly Guid TeacherId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private ServiceProvider provider = null!;

    [SetUp]
    public void SetUp()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLabVisibility();
        services.AddLabVisibilityAccess();
        services.AddAccessControl();
        provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var labs = provider.GetRequiredService<InMemoryLabPublicContentReader>();
        foreach (var (labId, state) in new[] { (DraftLabId, LabVisibilityState.Draft), (PublishedLabId, LabVisibilityState.Published) })
        {
            labs.Save(LabPublicContent.Create(
                labId,
                CourseId,
                TeacherId,
                state,
                "Analiza dnevnika",
                "Pronađi povezane događaje",
                [new PublicTask("t1", 1, "Koji događaj je prvi?", ["A", "B"])]));
        }
    }

    [TearDown]
    public async Task TearDown() => await provider.DisposeAsync();

    private ValueTask<AccessDecision> DecideAsEvaluator(string action, Guid labId) =>
        provider.GetRequiredService<IAccessDecision>().DecideAsync(
            new AccessRequest(
                new SubjectRef(EvaluatorPrincipal.Id, AccountState.Active),
                action,
                new ResourceRef("lab", labId.ToString()),
                Guid.NewGuid().ToString("N")));

    [TestCase(nameof(DraftLabId))]
    [TestCase(nameof(PublishedLabId))]
    public async Task Evaluator_IsAllowedOnlyToReadTheKey(string lab)
    {
        var labId = lab == nameof(DraftLabId) ? DraftLabId : PublishedLabId;

        Assert.That((await DecideAsEvaluator(LabVisibilityActions.KeyRead, labId)).Outcome, Is.EqualTo(AccessOutcome.Allow));
    }

    [TestCase(LabVisibilityActions.StudentView)]
    [TestCase(LabVisibilityActions.Preview)]
    [TestCase(LabVisibilityActions.KeyWrite)]
    [TestCase(LabVisibilityActions.Entry)]
    public async Task Evaluator_IsDeniedEveryOtherAction(string action)
    {
        var onDraft = await DecideAsEvaluator(action, DraftLabId);
        var onPublished = await DecideAsEvaluator(action, PublishedLabId);

        Assert.Multiple(() =>
        {
            Assert.That(onDraft.Outcome, Is.Not.EqualTo(AccessOutcome.Allow));
            Assert.That(onPublished.Outcome, Is.Not.EqualTo(AccessOutcome.Allow));
        });
    }

    // Ni članstvo upisano pod ID-jem evaluatora ne daje nastavnička prava: politike traže GUID korisnika.
    [TestCase(LabVisibilityActions.Preview)]
    [TestCase(LabVisibilityActions.KeyWrite)]
    public async Task Evaluator_GetsNoTeacherRights_EvenIfListedAsTeacher(string action)
    {
        provider.GetRequiredService<InMemoryCourseMembership>().Set(CourseId, Guid.Empty, LabVisibilityCourseRole.Teacher);

        Assert.That((await DecideAsEvaluator(action, DraftLabId)).Outcome, Is.Not.EqualTo(AccessOutcome.Allow));
    }
}
