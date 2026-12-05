using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Platform.Identity.Enums.Mfa;
using Platform.Identity.Interfaces;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models.Mfa;
using Platform.Identity.Services.Mfa;

namespace Platform.Identity.Tests.Services.Mfa;

[TestFixture]
[Category("IDN-09")]
public sealed class BackupCodeRedemptionServiceTests
{
    private const string ValidCode =
        "01234567-89ABCDEF-01234567-89ABCDEF";

    private static readonly string ValidHash =
        new('A', 64);

    private static readonly Guid UserId =
        Guid.Parse("10000000-0000-0000-0000-000000000001");

    private static readonly DateTimeOffset Now =
        new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private readonly Mock<IBackupCodeGenerator> _generator =
        new(MockBehavior.Strict);

    private readonly Mock<IBackupCodeConsumption> _consumption =
        new(MockBehavior.Strict);

    private readonly Mock<TimeProvider> _clock =
        new(MockBehavior.Strict);

    [SetUp]
    public void SetUp()
    {
        _generator.Reset();
        _consumption.Reset();
        _clock.Reset();
    }

    private BackupCodeRedemptionService CreateService()
    {
        return new BackupCodeRedemptionService(
            _generator.Object,
            _consumption.Object,
            _clock.Object,
            NullLogger<BackupCodeRedemptionService>.Instance);
    }

    private void SetupValidHash()
    {
        string hash = ValidHash;

        _generator
            .Setup(generator =>
                generator.TryComputeHash(
                    ValidCode,
                    out hash))
            .Returns(true);
    }

    [Test]
    public async Task RedeemAsync_ValidUnusedCode_ShouldReturnSuccess()
    {
        // Arrange
        SetupValidHash();

        _clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(Now);

        _consumption
            .Setup(store => store.TryConsumeAsync(
                UserId,
                ValidHash,
                Now,
                CancellationToken.None))
            .ReturnsAsync(true);

        BackupCodeRedemptionService service =
            CreateService();

        // Act
        BackupCodeRedemptionResult result =
            await service.RedeemAsync(
                UserId,
                ValidCode);

        // Assert
        Assert.That(result.IsSuccessful, Is.True);
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeRedemptionOutcome.Redeemed));

        _consumption.Verify(
            store => store.TryConsumeAsync(
                UserId,
                ValidHash,
                Now,
                CancellationToken.None),
            Times.Once);

        _consumption.VerifyNoOtherCalls();
    }

    [Test]
    public async Task RedeemAsync_AlreadyConsumedCode_ShouldReturnRejected()
    {
        // Arrange
        SetupValidHash();

        _clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(Now);

        _consumption
            .Setup(store => store.TryConsumeAsync(
                UserId,
                ValidHash,
                Now,
                CancellationToken.None))
            .ReturnsAsync(false);

        BackupCodeRedemptionService service =
            CreateService();

        // Act
        BackupCodeRedemptionResult result =
            await service.RedeemAsync(
                UserId,
                ValidCode);

        // Assert
        Assert.That(result.IsSuccessful, Is.False);
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeRedemptionOutcome.Rejected));

        _consumption.Verify(
            store => store.TryConsumeAsync(
                UserId,
                ValidHash,
                Now,
                CancellationToken.None),
            Times.Once);
    }

    [Test]
    public async Task RedeemAsync_EmptyUserId_ShouldReturnRejected()
    {
        // Arrange
        BackupCodeRedemptionService service =
            CreateService();

        // Act
        BackupCodeRedemptionResult result =
            await service.RedeemAsync(
                Guid.Empty,
                ValidCode);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeRedemptionOutcome.Rejected));

        _generator.VerifyNoOtherCalls();
        _consumption.VerifyNoOtherCalls();
        _clock.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase("123456")]
    [TestCase("invalid")]
    [TestCase("01234567-89ABCDEF-01234567-89ABCDEF ")]
    public async Task RedeemAsync_InvalidCodeLength_ShouldReturnRejected(
        string invalidCode)
    {
        // Arrange
        BackupCodeRedemptionService service =
            CreateService();

        // Act
        BackupCodeRedemptionResult result =
            await service.RedeemAsync(
                UserId,
                invalidCode);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeRedemptionOutcome.Rejected));

        _generator.VerifyNoOtherCalls();
        _consumption.VerifyNoOtherCalls();
        _clock.VerifyNoOtherCalls();
    }

    [Test]
    public async Task RedeemAsync_HashComputationRejected_ShouldReturnRejected()
    {
        // Arrange
        string rejectedHash = string.Empty;

        _generator
            .Setup(generator =>
                generator.TryComputeHash(
                    ValidCode,
                    out rejectedHash))
            .Returns(false);

        BackupCodeRedemptionService service =
            CreateService();

        // Act
        BackupCodeRedemptionResult result =
            await service.RedeemAsync(
                UserId,
                ValidCode);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeRedemptionOutcome.Rejected));

        _consumption.VerifyNoOtherCalls();
        _clock.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase("invalid")]
    [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [TestCase("ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ")]
    public async Task RedeemAsync_InvalidComputedHash_ShouldReturnRejected(
        string invalidHash)
    {
        // Arrange
        string hash = invalidHash;

        _generator
            .Setup(generator =>
                generator.TryComputeHash(
                    ValidCode,
                    out hash))
            .Returns(true);

        BackupCodeRedemptionService service =
            CreateService();

        // Act
        BackupCodeRedemptionResult result =
            await service.RedeemAsync(
                UserId,
                ValidCode);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeRedemptionOutcome.Rejected));

        _consumption.VerifyNoOtherCalls();
        _clock.VerifyNoOtherCalls();
    }

    [Test]
    public async Task RedeemAsync_InvalidClock_ShouldReturnUnavailable()
    {
        // Arrange
        SetupValidHash();

        _clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(default(DateTimeOffset));

        BackupCodeRedemptionService service =
            CreateService();

        // Act
        BackupCodeRedemptionResult result =
            await service.RedeemAsync(
                UserId,
                ValidCode);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeRedemptionOutcome.Unavailable));

        _consumption.VerifyNoOtherCalls();
    }

    [Test]
    public async Task RedeemAsync_DatabaseFailure_ShouldReturnUnavailable()
    {
        // Arrange
        SetupValidHash();

        _clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(Now);

        Mock<DbException> exception = new();

        _consumption
            .Setup(store => store.TryConsumeAsync(
                UserId,
                ValidHash,
                Now,
                CancellationToken.None))
            .ThrowsAsync(exception.Object);

        BackupCodeRedemptionService service =
            CreateService();

        // Act
        BackupCodeRedemptionResult result =
            await service.RedeemAsync(
                UserId,
                ValidCode);

        // Assert
        Assert.That(result.IsSuccessful, Is.False);

        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeRedemptionOutcome.Unavailable));
    }

    [Test]
    public async Task RedeemAsync_CryptographicFailure_ShouldReturnUnavailable()
    {
        // Arrange
        string hash = string.Empty;

        _generator
            .Setup(generator =>
                generator.TryComputeHash(
                    ValidCode,
                    out hash))
            .Throws(new CryptographicException(
                "Simulated cryptographic provider failure."));

        BackupCodeRedemptionService service =
            CreateService();

        // Act
        BackupCodeRedemptionResult result =
            await service.RedeemAsync(
                UserId,
                ValidCode);

        // Assert
        Assert.That(result.IsSuccessful, Is.False);

        Assert.That(
            result.Outcome,
            Is.EqualTo(
                BackupCodeRedemptionOutcome.Unavailable));

        _generator.Verify(
            generator => generator.TryComputeHash(
                ValidCode,
                out hash),
            Times.Once);

        _generator.VerifyNoOtherCalls();
        _consumption.VerifyNoOtherCalls();
        _clock.VerifyNoOtherCalls();
    }

    [Test]
    public void RedeemAsync_CancelledRequest_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource source = new();
        source.Cancel();

        BackupCodeRedemptionService service =
            CreateService();

        // Act & Assert
        Assert.That(
            async () => await service.RedeemAsync(
                UserId,
                ValidCode,
                source.Token),
            Throws.InstanceOf<OperationCanceledException>());

        _generator.VerifyNoOtherCalls();
        _consumption.VerifyNoOtherCalls();
        _clock.VerifyNoOtherCalls();
    }
}