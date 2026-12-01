using NUnit.Framework;
using Platform.LaboratoryPersistence.Application;
using Platform.Prerequisites.Domain;
using Platform.Prerequisites.Infrastructure;

namespace Platform.Prerequisites.Tests;

[TestFixture]
public class LabPrerequisiteStoreAdapterTests
{
    private readonly Guid _labA = Guid.NewGuid();
    private readonly Guid _labB = Guid.NewGuid();
    private readonly Guid _labC = Guid.NewGuid();

    private sealed class FakeStore : ILabPrerequisiteStore
    {
        private readonly List<(Guid LaboratoryId, Guid PrerequisiteId)> _items = new();

        public Task AddAsync(
            Guid laboratoryId,
            Guid prerequisiteLabId,
            CancellationToken ct = default)
        {
            _items.Add((laboratoryId, prerequisiteLabId));
            return Task.CompletedTask;
        }

        public Task RemoveAsync(
            Guid laboratoryId,
            Guid prerequisiteLabId,
            CancellationToken ct = default)
        {
            _items.Remove((laboratoryId, prerequisiteLabId));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Guid>> GetIdsAsync(
            Guid laboratoryId,
            CancellationToken ct = default)
        {
            IReadOnlyList<Guid> result = _items
                .Where(item => item.LaboratoryId == laboratoryId)
                .Select(item => item.PrerequisiteId)
                .ToList();

            return Task.FromResult(result);
        }

        public Task<T> RunInPrerequisiteLockAsync<T>(
            Func<CancellationToken, Task<T>> action,
            CancellationToken ct = default)
        {
            return action(ct);
        }
    }

    [Test]
    public async Task AddAsync_TwoLaboratoryCycle_IsRejected()
    {
        var adapter = new LabPrerequisiteStoreAdapter(new FakeStore());

        var initial = await adapter.AddAsync(
            LabPrerequisite.Create(_labA, _labB).Value!);

        Assert.That(initial.IsSuccess, Is.True);
        Assert.That(initial.Value, Is.EqualTo(AddPrerequisiteResult.Added));

        var result = await adapter.AddAsync(
            LabPrerequisite.Create(_labB, _labA).Value!);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value,
                Is.EqualTo(AddPrerequisiteResult.WouldCreateCycle));
        });
    }

    [Test]
    public async Task AddAsync_ThreeLaboratoryCycle_IsRejected()
    {
        var adapter = new LabPrerequisiteStoreAdapter(new FakeStore());

        var first = await adapter.AddAsync(
            LabPrerequisite.Create(_labA, _labB).Value!);

        var second = await adapter.AddAsync(
            LabPrerequisite.Create(_labB, _labC).Value!);

        Assert.Multiple(() =>
        {
            Assert.That(first.IsSuccess, Is.True);
            Assert.That(first.Value, Is.EqualTo(AddPrerequisiteResult.Added));
            Assert.That(second.IsSuccess, Is.True);
            Assert.That(second.Value, Is.EqualTo(AddPrerequisiteResult.Added));
        });

        var result = await adapter.AddAsync(
            LabPrerequisite.Create(_labC, _labA).Value!);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value,
                Is.EqualTo(AddPrerequisiteResult.WouldCreateCycle));
        });
    }

    [Test]
    public async Task AddAsync_NormalChain_IsAdded()
    {
        var adapter = new LabPrerequisiteStoreAdapter(new FakeStore());

        var initial = await adapter.AddAsync(
            LabPrerequisite.Create(_labA, _labB).Value!);

        Assert.That(initial.IsSuccess, Is.True);
        Assert.That(initial.Value, Is.EqualTo(AddPrerequisiteResult.Added));

        var result = await adapter.AddAsync(
            LabPrerequisite.Create(_labB, _labC).Value!);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value,
                Is.EqualTo(AddPrerequisiteResult.Added));
        });
    }

    [Test]
    public async Task GetForLaboratoryAsync_StorageFails_ReturnsFailure()
    {
        var adapter = new LabPrerequisiteStoreAdapter(
            new FailingPrerequisiteStore());

        var result = await adapter.GetForLaboratoryAsync(
            Guid.NewGuid(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);

            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));

            Assert.That(result.Value, Is.Null);
        });
    }

    [Test]
    public async Task AddAsync_StorageFails_ReturnsFailure()
    {
        var adapter = new LabPrerequisiteStoreAdapter(
            new FailingPrerequisiteStore());

        var prerequisite = LabPrerequisite.Create(_labA, _labB);

        Assert.That(prerequisite.IsSuccess, Is.True);

        var result = await adapter.AddAsync(prerequisite.Value!);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);

            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));
        });
    }

    [Test]
    public async Task RemoveAsync_StorageFails_ReturnsFailure()
    {
        var adapter = new LabPrerequisiteStoreAdapter(
            new FailingPrerequisiteStore());

        var prerequisite = LabPrerequisite.Create(_labA, _labB);

        Assert.That(prerequisite.IsSuccess, Is.True);

        var result = await adapter.RemoveAsync(prerequisite.Value!);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);

            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));
        });
    }

    private sealed class FailingPrerequisiteStore : ILabPrerequisiteStore
    {
        public Task<IReadOnlyList<Guid>> GetIdsAsync(
            Guid laboratoryId,
            CancellationToken ct = default)
        {
            return Task.FromException<IReadOnlyList<Guid>>(
                new TimeoutException("Simulated storage failure"));
        }

        public Task AddAsync(
            Guid laboratoryId,
            Guid prerequisiteLabId,
            CancellationToken ct = default)
        {
            return Task.FromException(
                new TimeoutException("Simulated storage failure"));
        }

        public Task RemoveAsync(
            Guid laboratoryId,
            Guid prerequisiteLabId,
            CancellationToken ct = default)
        {
            return Task.FromException(
                new TimeoutException("Simulated storage failure"));
        }

        public Task<T> RunInPrerequisiteLockAsync<T>(
            Func<CancellationToken, Task<T>> action,
            CancellationToken ct = default)
        {
            return action(ct);
        }
    }
}