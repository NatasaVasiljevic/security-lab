using Microsoft.Extensions.Logging;
using Moq;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

public abstract class PasswordResetTokenIssuerTestBase
{
    protected const string RawToken =
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopA";

    protected const string TokenHash =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    protected static readonly Guid AccountId =
        Guid.Parse("11111111-1111-4111-8111-111111111111");

    protected static readonly DateTimeOffset Now =
        new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    protected static readonly TimeSpan TokenLifetime =
        TimeSpan.FromMinutes(30);

    protected Mock<IResetTokenGenerator> Generator
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<IPasswordResetTokenStore> Store
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<IPasswordResetLinkSender> Sender
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<TimeProvider> Clock
        { get; private set; } = new(MockBehavior.Strict);

    protected Mock<ILogger<PasswordResetTokenIssuer>> Logger
        { get; private set; } = new();

    protected PasswordResetTokenIssuer CreateIssuer()
    {
        return new PasswordResetTokenIssuer(
            Generator.Object,
            Store.Object,
            Sender.Object,
            Clock.Object,
            Logger.Object);
    }

    [SetUp]
    public void SetUpIssuerDependencies()
    {
        Generator = new(MockBehavior.Strict);
        Store = new(MockBehavior.Strict);
        Sender = new(MockBehavior.Strict);
        Clock = new(MockBehavior.Strict);
        Logger = new();

        string hash = TokenHash;

        Generator
            .Setup(generator => generator.GenerateToken())
            .Returns(RawToken);

        Generator
            .Setup(generator =>
                generator.TryComputeHash(RawToken, out hash))
            .Returns(true);

        Clock
            .Setup(clock => clock.GetUtcNow())
            .Returns(Now);
    }

    protected void SetupSave(
        bool isSaved,
        CancellationToken cancellationToken = default)
    {
        Store
            .Setup(store => store.TrySaveAsync(
                It.IsAny<PasswordResetToken>(),
                cancellationToken))
            .ReturnsAsync(isSaved);
    }

    protected void SetupDelivery(
        PasswordResetLinkDeliveryResult result,
        CancellationToken cancellationToken = default)
    {
        Sender
            .Setup(sender => sender.SendAsync(
                AccountId,
                RawToken,
                Now.Add(TokenLifetime),
                cancellationToken))
            .ReturnsAsync(result);
    }

    protected void VerifySave(
        CancellationToken cancellationToken = default)
    {
        Store.Verify(
            store => store.TrySaveAsync(
                It.Is<PasswordResetToken>(token =>
                    token.Id != Guid.Empty &&
                    token.UserId == AccountId &&
                    token.TokenHash == TokenHash &&
                    token.CreatedAt == Now &&
                    token.ExpiresAt ==
                        Now.Add(TokenLifetime) &&
                    token.CreatedAt.Offset == TimeSpan.Zero &&
                    token.ExpiresAt.Offset == TimeSpan.Zero &&
                    !token.IsUsed &&
                    token.UsedAt == default &&
                    token.IsValid()),
                cancellationToken),
            Times.Once());

        Store.VerifyNoOtherCalls();
    }

    protected void VerifyDelivery(
        CancellationToken cancellationToken = default)
    {
        Sender.Verify(
            sender => sender.SendAsync(
                AccountId,
                RawToken,
                Now.Add(TokenLifetime),
                cancellationToken),
            Times.Once());

        Sender.VerifyNoOtherCalls();
    }

    protected void VerifyNoPersistenceOrDelivery()
    {
        Store.VerifyNoOtherCalls();
        Sender.VerifyNoOtherCalls();
    }

    protected void VerifyWarning(string message)
    {
        Logger.Verify(
            logger => logger.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, type) =>
                    string.Equals(
                        Convert.ToString(state),
                        message,
                        StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once());
    }
}
