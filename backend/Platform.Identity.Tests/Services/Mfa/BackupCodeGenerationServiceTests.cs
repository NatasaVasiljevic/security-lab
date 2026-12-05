using System.Data.Common;
using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Platform.Identity.Enums.Mfa;
using Platform.Identity.Interfaces;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models;
using Platform.Identity.Models.Mfa;
using Platform.Identity.Services.Mfa;

namespace Platform.Identity.Tests.Services.Mfa;

[TestFixture]
[Category("IDN-09")]
public sealed class BackupCodeGenerationServiceTests
{
    private static readonly Guid UserId =
        Guid.Parse("10000000-0000-0000-0000-000000000001");

    private static readonly DateTimeOffset Now =
        new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private readonly Mock<IBackupCodeGenerator> _generator =
        new(MockBehavior.Strict);

    private readonly Mock<IBackupCodeStore> _store =
        new(MockBehavior.Strict);

    private readonly Mock<TimeProvider> _clock =
        new(MockBehavior.Strict);

    [SetUp]
    public void SetUp()
    {
        _generator.Reset();
        _store.Reset();
        _clock.Reset();
    }

    private BackupCodeGenerationService CreateService()
    {
        return new BackupCodeGenerationService(
            _generator.Object,
            _store.Object,
            _clock.Object,
            NullLogger<BackupCodeGenerationService>.Instance);
    }

    private static string CreateCode(int number)
    {
        string hex = number.ToString(
            "X8",
            CultureInfo.InvariantCulture);

        return $"{hex}-01234567-89ABCDEF-01234567";
    }

    private static string CreateHash(int number)
    {
        return number.ToString(
            "X64",
            CultureInfo.InvariantCulture);
    }

    private void SetupValidGeneration()
    {
        _clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(Now);

        int generated = 0;

        _generator
            .Setup(generator => generator.GenerateCode())
            .Returns(() => CreateCode(++generated));

        for (int index = 1; index <= 10; index++)
        {
            string code = CreateCode(index);
            string hash = CreateHash(index);

            _generator
                .Setup(generator =>
                    generator.TryComputeHash(
                        code,
                        out hash))
                .Returns(true);
        }
    }

    [Test]
    public async Task GenerateAsync_ValidAccount_ShouldReturnTenUniqueCodes()
    {
        // Arrange
        SetupValidGeneration();

        List<BackupCodeRecord> storedRecords = new();

        _store
            .Setup(store => store.TryReplaceUnusedAsync(
                UserId,
                It.IsAny<IReadOnlyList<BackupCodeRecord>>(),
                Now,
                CancellationToken.None))
            .Callback<Guid,
                IReadOnlyList<BackupCodeRecord>,
                DateTimeOffset,
                CancellationToken>(
                (_, records, _, _) =>
                    storedRecords.AddRange(records))
            .ReturnsAsync(true);

        BackupCodeGenerationService service =
            CreateService();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(UserId);

        // Assert
        Assert.That(result.IsSuccessful, Is.True);

        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeGenerationOutcome.Generated));

        Assert.That(result.Codes, Has.Count.EqualTo(10));
        Assert.That(result.Codes, Is.Unique);
        Assert.That(storedRecords, Has.Count.EqualTo(10));

        Assert.That(
            storedRecords.Select(record => record.CodeHash),
            Is.Unique);

        for (int index = 0; index < storedRecords.Count; index++)
        {
            BackupCodeRecord record = storedRecords[index];

            Assert.That(record.UserId, Is.EqualTo(UserId));
            Assert.That(record.CreatedAt, Is.EqualTo(Now));
            Assert.That(record.IsUsed, Is.False);
            Assert.That(record.UsedAt, Is.EqualTo(default(DateTimeOffset)));
            Assert.That(record.IsValid(), Is.True);

            Assert.That(
                record.CodeHash,
                Is.EqualTo(CreateHash(index + 1)));

            Assert.That(
                record.CodeHash,
                Is.Not.EqualTo(result.Codes[index]));
        }

        _store.Verify(store => store.TryReplaceUnusedAsync(
            UserId,
            It.IsAny<IReadOnlyList<BackupCodeRecord>>(),
            Now,
            CancellationToken.None),
            Times.Once);

        _store.VerifyNoOtherCalls();
    }

    [Test]
    public async Task GenerateAsync_EmptyUserId_ShouldReturnRejected()
    {
        // Arrange
        BackupCodeGenerationService service =
            CreateService();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(Guid.Empty);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeGenerationOutcome.Rejected));

        Assert.That(result.Codes, Is.Empty);

        _generator.VerifyNoOtherCalls();
        _store.VerifyNoOtherCalls();
        _clock.VerifyNoOtherCalls();
    }

    [Test]
    public async Task GenerateAsync_InvalidClock_ShouldReturnUnavailable()
    {
        // Arrange
        _clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(default(DateTimeOffset));

        BackupCodeGenerationService service =
            CreateService();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(UserId);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeGenerationOutcome.Unavailable));

        Assert.That(result.Codes, Is.Empty);

        _generator.VerifyNoOtherCalls();
        _store.VerifyNoOtherCalls();
    }

    [Test]
    public async Task GenerateAsync_InvalidGeneratedCode_ShouldReturnUnavailable()
    {
        // Arrange
        _clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(Now);

        _generator
            .Setup(generator => generator.GenerateCode())
            .Returns("invalid");

        BackupCodeGenerationService service =
            CreateService();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(UserId);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeGenerationOutcome.Unavailable));

        Assert.That(result.Codes, Is.Empty);

        _store.VerifyNoOtherCalls();
    }

    [Test]
    public async Task GenerateAsync_RejectedHashComputation_ShouldReturnUnavailable()
    {
        // Arrange
        string code = CreateCode(1);
        string hash = string.Empty;

        _clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(Now);

        _generator
            .Setup(generator => generator.GenerateCode())
            .Returns(code);

        _generator
            .Setup(generator =>
                generator.TryComputeHash(code, out hash))
            .Returns(false);

        BackupCodeGenerationService service =
            CreateService();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(UserId);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeGenerationOutcome.Unavailable));

        Assert.That(result.Codes, Is.Empty);

        _store.VerifyNoOtherCalls();
    }

    [Test]
    public async Task GenerateAsync_RepeatedDuplicateCodes_ShouldStopAfterThirtyAttempts()
    {
        // Arrange
        string code = CreateCode(1);
        string hash = CreateHash(1);

        _clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(Now);

        _generator
            .Setup(generator => generator.GenerateCode())
            .Returns(code);

        _generator
            .Setup(generator =>
                generator.TryComputeHash(code, out hash))
            .Returns(true);

        BackupCodeGenerationService service =
            CreateService();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(UserId);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeGenerationOutcome.Unavailable));

        Assert.That(result.Codes, Is.Empty);

        _generator.Verify(
            generator => generator.GenerateCode(),
            Times.Exactly(30));

        _store.VerifyNoOtherCalls();
    }

    [Test]
    public async Task GenerateAsync_PersistenceRejected_ShouldReturnNoRawCodes()
    {
        // Arrange
        SetupValidGeneration();

        _store
            .Setup(store => store.TryReplaceUnusedAsync(
                UserId,
                It.IsAny<IReadOnlyList<BackupCodeRecord>>(),
                Now,
                CancellationToken.None))
            .ReturnsAsync(false);

        BackupCodeGenerationService service =
            CreateService();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(UserId);

        // Assert
        Assert.That(result.IsSuccessful, Is.False);

        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeGenerationOutcome.Unavailable));

        Assert.That(result.Codes, Is.Empty);
    }

    [Test]
    public async Task GenerateAsync_DatabaseFailure_ShouldReturnNoRawCodes()
    {
        // Arrange
        SetupValidGeneration();

        Mock<DbException> exception = new();

        _store
            .Setup(store => store.TryReplaceUnusedAsync(
                UserId,
                It.IsAny<IReadOnlyList<BackupCodeRecord>>(),
                Now,
                CancellationToken.None))
            .ThrowsAsync(exception.Object);

        BackupCodeGenerationService service =
            CreateService();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(UserId);

        // Assert
        Assert.That(result.IsSuccessful, Is.False);

        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeGenerationOutcome.Unavailable));

        Assert.That(result.Codes, Is.Empty);
    }

    [Test]
    public async Task GenerateAsync_SuccessfulGeneration_ShouldNotExposeCodesInToString()
    {
        // Arrange
        SetupValidGeneration();

        _store
            .Setup(store => store.TryReplaceUnusedAsync(
                UserId,
                It.IsAny<IReadOnlyList<BackupCodeRecord>>(),
                Now,
                CancellationToken.None))
            .ReturnsAsync(true);

        BackupCodeGenerationService service =
            CreateService();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(UserId);

        string representation = result.ToString();

        // Assert
        Assert.That(result.IsSuccessful, Is.True);

        foreach (string code in result.Codes)
        {
            Assert.That(
                representation,
                Does.Not.Contain(code));
        }
    }

    [Test]
    public void GenerateAsync_CancelledRequest_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource source = new();
        source.Cancel();

        BackupCodeGenerationService service =
            CreateService();

        // Act & Assert
        Assert.That(
            async () => await service.GenerateAsync(
                UserId,
                source.Token),
            Throws.InstanceOf<OperationCanceledException>());

        _generator.VerifyNoOtherCalls();
        _store.VerifyNoOtherCalls();
        _clock.VerifyNoOtherCalls();
    }
}