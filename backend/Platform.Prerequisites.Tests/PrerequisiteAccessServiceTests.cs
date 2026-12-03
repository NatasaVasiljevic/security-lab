using NUnit.Framework;
using Platform.Prerequisites.Application;
using Platform.Prerequisites.Domain;
using Platform.Prerequisites.Infrastructure;
using Platform.Prerequisites.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Platform.Prerequisites.Tests;

[TestFixture]
public class PrerequisiteAccessServiceTests
{
    [Test]
    public async Task CheckAccessAsync_AllPrerequisitesCompleted_ReturnsUnlocked()
    {
        Guid studentId = Guid.NewGuid();
        Guid laboratoryId = Guid.NewGuid();
        Guid prerequisiteId = Guid.NewGuid();

        var prerequisiteRepository = new InMemoryPrerequisiteRepository();
        var completedLaboratories = new StubCompletedLaboratories();

        var added = await prerequisiteRepository.AddAsync(
            LabPrerequisite.Create(laboratoryId, prerequisiteId).Value!);

        Assert.That(added.IsSuccess, Is.True);
        Assert.That(added.Value, Is.EqualTo(AddPrerequisiteResult.Added));

        completedLaboratories.MarkCompleted(studentId, prerequisiteId);

        var service = new PrerequisiteAccessService(
            prerequisiteRepository,
            completedLaboratories);

        var result = await service.CheckAccessAsync(
            studentId, laboratoryId);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.IsUnlocked, Is.True);
            Assert.That(result.MissingPrerequisites, Is.Empty);
            Assert.That(result.Error, Is.Null);
        });
    }

    [Test]
    public async Task CheckAccessAsync_PrerequisiteNotCompleted_ReturnsLocked()
    {
        Guid studentId = Guid.NewGuid();
        Guid laboratoryId = Guid.NewGuid();
        Guid prerequisiteId = Guid.NewGuid();

        var prerequisiteRepository = new InMemoryPrerequisiteRepository();
        var completedLaboratories = new StubCompletedLaboratories();

        var added = await prerequisiteRepository.AddAsync(
            LabPrerequisite.Create(laboratoryId, prerequisiteId).Value!);

        Assert.That(added.IsSuccess, Is.True);
        Assert.That(added.Value, Is.EqualTo(AddPrerequisiteResult.Added));

        var service = new PrerequisiteAccessService(
            prerequisiteRepository,
            completedLaboratories);

        var result = await service.CheckAccessAsync(
            studentId, laboratoryId);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.IsUnlocked, Is.False);
            Assert.That(result.MissingPrerequisites,
                Contains.Item(prerequisiteId));
            Assert.That(result.Error, Is.Null);
        });
    }

    [Test]
    public async Task CheckAccessAsync_NoPrerequisites_ReturnsUnlocked()
    {
        Guid studentId = Guid.NewGuid();
        Guid laboratoryId = Guid.NewGuid();

        var service = new PrerequisiteAccessService(
            new InMemoryPrerequisiteRepository(),
            new StubCompletedLaboratories());

        var result = await service.CheckAccessAsync(
            studentId, laboratoryId);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.IsUnlocked, Is.True);
            Assert.That(result.MissingPrerequisites, Is.Empty);
            Assert.That(result.Error, Is.Null);
        });
    }

    [Test]
    public async Task CheckAccessAsync_MultiplePrerequisites_ReturnsOnlyMissingOnes()
    {
        Guid studentId = Guid.NewGuid();
        Guid laboratoryId = Guid.NewGuid();

        Guid firstPrerequisiteId = Guid.NewGuid();
        Guid secondPrerequisiteId = Guid.NewGuid();

        var prerequisiteRepository = new InMemoryPrerequisiteRepository();
        var completedLaboratories = new StubCompletedLaboratories();

        var first = await prerequisiteRepository.AddAsync(
            LabPrerequisite.Create(
                laboratoryId, firstPrerequisiteId).Value!);

        var second = await prerequisiteRepository.AddAsync(
            LabPrerequisite.Create(
                laboratoryId, secondPrerequisiteId).Value!);

        Assert.Multiple(() =>
        {
            Assert.That(first.IsSuccess, Is.True);
            Assert.That(first.Value, Is.EqualTo(AddPrerequisiteResult.Added));
            Assert.That(second.IsSuccess, Is.True);
            Assert.That(second.Value, Is.EqualTo(AddPrerequisiteResult.Added));
        });

        completedLaboratories.MarkCompleted(
            studentId, firstPrerequisiteId);

        var service = new PrerequisiteAccessService(
            prerequisiteRepository,
            completedLaboratories);

        var result = await service.CheckAccessAsync(
            studentId, laboratoryId);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.IsUnlocked, Is.False);
            Assert.That(result.MissingPrerequisites, Has.Count.EqualTo(1));
            Assert.That(result.MissingPrerequisites,
                Contains.Item(secondPrerequisiteId));
            Assert.That(result.Error, Is.Null);
        });
    }

    [Test]
    public async Task CheckAccessAsync_EmptyStudentId_ReturnsFailure()
    {
        var service = new PrerequisiteAccessService(
            new InMemoryPrerequisiteRepository(),
            new StubCompletedLaboratories());

        var result = await service.CheckAccessAsync(
            Guid.Empty, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.IsUnlocked, Is.False);
            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteAccessError.InvalidStudentId));
        });
    }

    [Test]
    public async Task CheckAccessAsync_EmptyLaboratoryId_ReturnsFailure()
    {
        var service = new PrerequisiteAccessService(
            new InMemoryPrerequisiteRepository(),
            new StubCompletedLaboratories());

        var result = await service.CheckAccessAsync(
            Guid.NewGuid(), Guid.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.IsUnlocked, Is.False);
            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteAccessError.InvalidLaboratoryId));
        });
    }

    [Test]
    public async Task CheckAccessAsync_StorageUnavailable_ReturnsFailureAndLocked()
    {
        var service = new PrerequisiteAccessService(
            new UnavailablePrerequisiteRepository(),
            new StubCompletedLaboratories());

        var result = await service.CheckAccessAsync(
            Guid.NewGuid(), Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.IsUnlocked, Is.False);
            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteAccessError.StorageUnavailable));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CheckAccessAsync_CompletedStorageTimeout_ReturnsFailureAndLocked(
    bool hasPrerequisites)
    {
        Guid studentId = Guid.NewGuid();
        Guid laboratoryId = Guid.NewGuid();

        var repository = new InMemoryPrerequisiteRepository();

        if (hasPrerequisites)
        {
            var added = await repository.AddAsync(
                LabPrerequisite.Create(
                    laboratoryId, Guid.NewGuid()).Value!);

            Assert.That(added.IsSuccess, Is.True);
        }

        var service = new PrerequisiteAccessService(
            repository,
            new FailingCompletedLaboratories(
                new TimeoutException()));

        var result = await service.CheckAccessAsync(
            studentId, laboratoryId);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.IsUnlocked, Is.False);
            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteAccessError.StorageUnavailable));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CheckAccessAsync_CompletedDatabaseFailure_ReturnsFailureAndLocked(
        bool hasPrerequisites)
    {
        Guid studentId = Guid.NewGuid();
        Guid laboratoryId = Guid.NewGuid();

        var repository = new InMemoryPrerequisiteRepository();

        if (hasPrerequisites)
        {
            var added = await repository.AddAsync(
                LabPrerequisite.Create(
                    laboratoryId, Guid.NewGuid()).Value!);

            Assert.That(added.IsSuccess, Is.True);
        }

        var service = new PrerequisiteAccessService(
            repository,
            new FailingCompletedLaboratories(
                new DbUpdateException("Simulated database failure")));

        var result = await service.CheckAccessAsync(
            studentId, laboratoryId);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.IsUnlocked, Is.False);
            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteAccessError.StorageUnavailable));
        });
    }

    [Test]
    public void CheckAccessAsync_CompletedStorageCancellation_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();

        var service = new PrerequisiteAccessService(
            new InMemoryPrerequisiteRepository(),
            new FailingCompletedLaboratories(
                new OperationCanceledException(cancellation.Token)));

        Assert.ThrowsAsync<OperationCanceledException>(
            async () => await service.CheckAccessAsync(
                Guid.NewGuid(),
                Guid.NewGuid(),
                cancellation.Token));
    }

    private sealed class FailingCompletedLaboratories
        : ICompletedLaboratories
    {
        private readonly Exception _exception;

        public FailingCompletedLaboratories(Exception exception)
        {
            _exception = exception;
        }

        public Task<IReadOnlySet<Guid>> GetCompletedAsync(
            Guid studentId,
            CancellationToken cancellationToken = default)
        {
            return Task.FromException<IReadOnlySet<Guid>>(
                _exception);
        }
    }
}