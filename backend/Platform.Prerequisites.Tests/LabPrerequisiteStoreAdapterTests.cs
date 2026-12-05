using NUnit.Framework;
using Platform.LaboratoryPersistence.Application;
using Platform.Prerequisites.Domain;
using Platform.Prerequisites.Infrastructure;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Platform.Prerequisites.Tests;

[TestFixture]
public class LabPrerequisiteStoreAdapterTests
{
    private readonly Guid _labA = Guid.NewGuid();
    private readonly Guid _labB = Guid.NewGuid();
    private readonly Guid _labC = Guid.NewGuid();

    private sealed class FakeStore(bool rejectWrite = false, bool rejectLock = false) : ILabPrerequisiteStore
    {
        private readonly List<(Guid LaboratoryId, Guid PrerequisiteId)> _items = new();

        public Task<PrerequisiteStoreResult<bool>> AddAsync(
            Guid laboratoryId,
            Guid prerequisiteLabId,
            CancellationToken ct = default)
        {
            if (rejectWrite)
                return Task.FromResult(PrerequisiteStoreResult<bool>.InvalidInput);
            _items.Add((laboratoryId, prerequisiteLabId));
            return Task.FromResult(PrerequisiteStoreResult<bool>.Success(true));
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

        public async Task<PrerequisiteStoreResult<T>> RunInPrerequisiteLockAsync<T>(
            Func<CancellationToken, Task<T>> action,
            CancellationToken ct = default)
        {
            if (rejectLock)
                return PrerequisiteStoreResult<T>.InvalidInput;
            return PrerequisiteStoreResult<T>.Success(await action(ct));
        }
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task Storage_InvalidInputResult_IsNotReportedAsAdded(bool rejectWrite, bool rejectLock)
    {
        var store = new FakeStore(rejectWrite, rejectLock);
        var adapter = new LabPrerequisiteStoreAdapter(store);

        var result = await adapter.AddAsync(LabPrerequisite.Create(_labA, _labB).Value!);
        var edges = await store.GetIdsAsync(_labA);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Error, Is.EqualTo(PrerequisiteRepositoryError.InvalidPrerequisite));
            Assert.That(edges, Is.Empty);
        });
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

    private sealed class SimulatedDbException : DbException
    {
        public SimulatedDbException()
            : base("Simulated database failure")
        {
        }
    }

    [Test]
    public async Task Storage_DbException_ReturnsFailure()
    {
        var adapter = new LabPrerequisiteStoreAdapter(
            new FailingPrerequisiteStore(
                new SimulatedDbException()));

        var result = await adapter.GetForLaboratoryAsync(_labA);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error,
            Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));
    }

    [Test]
    public async Task Storage_DbUpdateException_ReturnsFailure()
    {
        var adapter = new LabPrerequisiteStoreAdapter(
            new FailingPrerequisiteStore(
                new DbUpdateException(
                    "Simulated database update failure",
                    new SimulatedDbException())));

        var prerequisite = LabPrerequisite.Create(_labA, _labB).Value!;

        var result = await adapter.AddAsync(prerequisite);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error,
            Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));
    }

    [Test]
    public void Storage_Cancellation_IsPropagated()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var adapter = new LabPrerequisiteStoreAdapter(
            new FailingPrerequisiteStore(
                new OperationCanceledException(cts.Token)));

        var prerequisite = LabPrerequisite.Create(_labA, _labB).Value!;

        Assert.CatchAsync<OperationCanceledException>(async () =>
        {
            await adapter.AddAsync(prerequisite, cts.Token);
        });

        Assert.CatchAsync<OperationCanceledException>(async () =>
        {
            await adapter.RemoveAsync(prerequisite, cts.Token);
        });

        Assert.CatchAsync<OperationCanceledException>(async () =>
        {
            await adapter.GetForLaboratoryAsync(_labA, cts.Token);
        });
    }

    [Test]
    public async Task Storage_WrappedDatabaseUpdateFailure_ReturnsFailureForEveryOperation()
    {
        var adapter = new LabPrerequisiteStoreAdapter(new FailingPrerequisiteStore(
            new InvalidOperationException("Transient storage failure",
                new DbUpdateException("Database update failed", new SimulatedDbException()))));
        var prerequisite = LabPrerequisite.Create(_labA, _labB).Value!;

        var added = await adapter.AddAsync(prerequisite);
        var removed = await adapter.RemoveAsync(prerequisite);
        var read = await adapter.GetForLaboratoryAsync(_labA);

        Assert.Multiple(() =>
        {
            Assert.That(added.Error, Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));
            Assert.That(removed.Error, Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));
            Assert.That(read.Error, Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));
        });
    }

    [Test]
    public void Storage_UnexpectedException_IsNotHidden()
    {
        var adapter = new LabPrerequisiteStoreAdapter(
            new FailingPrerequisiteStore(
                new InvalidOperationException("Unexpected failure")));

        Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await adapter.GetForLaboratoryAsync(_labA);
        });
    }

    private sealed class FailingPrerequisiteStore : ILabPrerequisiteStore
    {
        private readonly Exception _exception;

        public FailingPrerequisiteStore(Exception? exception = null)
        {
            _exception = exception ??
                new TimeoutException("Simulated storage failure");
        }

        public Task<IReadOnlyList<Guid>> GetIdsAsync(
            Guid laboratoryId,
            CancellationToken ct = default)
        {
            return Task.FromException<IReadOnlyList<Guid>>(
                _exception);
        }

        public Task<PrerequisiteStoreResult<bool>> AddAsync(
            Guid laboratoryId,
            Guid prerequisiteLabId,
            CancellationToken ct = default)
        {
            return Task.FromException<PrerequisiteStoreResult<bool>>(_exception);
        }

        public Task RemoveAsync(
            Guid laboratoryId,
            Guid prerequisiteLabId,
            CancellationToken ct = default)
        {
            return Task.FromException(_exception);
        }

        public async Task<PrerequisiteStoreResult<T>> RunInPrerequisiteLockAsync<T>(
            Func<CancellationToken, Task<T>> action,
            CancellationToken ct = default)
        {
            return PrerequisiteStoreResult<T>.Success(await action(ct));
        }
    }
}
