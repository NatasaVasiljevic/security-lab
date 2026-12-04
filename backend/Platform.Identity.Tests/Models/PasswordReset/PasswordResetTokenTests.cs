using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Tests.Models.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class PasswordResetTokenTests
{
    private const string ValidHash =
        "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    private static readonly DateTimeOffset CreatedAt =
        new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);

    private static PasswordResetToken CreateToken()
    {
        bool created = PasswordResetToken.TryCreate(
            Guid.NewGuid(),
            ValidHash,
            CreatedAt,
            CreatedAt.AddMinutes(15),
            out PasswordResetToken token);

        Assert.That(created, Is.True);

        return token;
    }

    [Test]
    public void TryCreate_ValidInput_CreatesUnusedToken()
    {
        // Arrange
        Guid userId = Guid.NewGuid();
        DateTimeOffset expiresAt = CreatedAt.AddMinutes(15);

        // Act
        bool created = PasswordResetToken.TryCreate(
            userId,
            ValidHash,
            CreatedAt,
            expiresAt,
            out PasswordResetToken token);

        // Assert
        Assert.That(created, Is.True);
        Assert.That(token.IsValid(), Is.True);
        Assert.That(token.Id, Is.Not.EqualTo(Guid.Empty));
        Assert.That(token.UserId, Is.EqualTo(userId));
        Assert.That(token.TokenHash, Is.EqualTo(ValidHash));
        Assert.That(token.CreatedAt, Is.EqualTo(CreatedAt));
        Assert.That(token.ExpiresAt, Is.EqualTo(expiresAt));
        Assert.That(token.IsUsed, Is.False);
        Assert.That(token.UsedAt, Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public void TryCreate_EmptyUserId_ReturnsFalse()
    {
        // Arrange
        DateTimeOffset expiresAt = CreatedAt.AddMinutes(15);

        // Act
        bool created = PasswordResetToken.TryCreate(
            Guid.Empty,
            ValidHash,
            CreatedAt,
            expiresAt,
            out PasswordResetToken token);

        // Assert
        Assert.That(created, Is.False);
        Assert.That(token.IsValid(), Is.False);
        Assert.That(token.CanBeUsed(CreatedAt), Is.False);
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase(" \t ")]
    [TestCase("invalid-hash")]
    public void TryCreate_InvalidHash_ReturnsFalse(string hash)
    {
        // Arrange
        Guid userId = Guid.NewGuid();

        // Act
        bool created = PasswordResetToken.TryCreate(
            userId,
            hash,
            CreatedAt,
            CreatedAt.AddMinutes(15),
            out PasswordResetToken token);

        // Assert
        Assert.That(created, Is.False);
        Assert.That(token.IsValid(), Is.False);
        Assert.That(token.CanBeUsed(CreatedAt), Is.False);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(63)]
    [TestCase(65)]
    [TestCase(128)]
    public void TryCreate_InvalidHashLength_ReturnsFalse(int length)
    {
        // Arrange
        string hash = new('A', length);

        // Act
        bool created = PasswordResetToken.TryCreate(
            Guid.NewGuid(),
            hash,
            CreatedAt,
            CreatedAt.AddMinutes(15),
            out PasswordResetToken token);

        // Assert
        Assert.That(created, Is.False);
        Assert.That(token.IsValid(), Is.False);
    }

    [TestCase('G')]
    [TestCase('Z')]
    [TestCase('a')]
    [TestCase('f')]
    [TestCase(' ')]
    [TestCase('-')]
    [TestCase('\t')]
    [TestCase('\uFF21')]
    public void TryCreate_InvalidHashCharacter_ReturnsFalse(char character)
    {
        // Arrange
        string hash = new string('A', 63) + character;

        // Act
        bool created = PasswordResetToken.TryCreate(
            Guid.NewGuid(),
            hash,
            CreatedAt,
            CreatedAt.AddMinutes(15),
            out PasswordResetToken token);

        // Assert
        Assert.That(created, Is.False);
        Assert.That(token.IsValid(), Is.False);
    }

    [Test]
    public void TryCreate_DefaultCreatedAt_ReturnsFalse()
    {
        // Arrange
        DateTimeOffset createdAt = default;

        // Act
        bool created = PasswordResetToken.TryCreate(
            Guid.NewGuid(),
            ValidHash,
            createdAt,
            CreatedAt.AddMinutes(15),
            out PasswordResetToken token);

        // Assert
        Assert.That(created, Is.False);
        Assert.That(token.IsValid(), Is.False);
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void TryCreate_InvalidExpiration_ReturnsFalse(int minutes)
    {
        // Arrange
        DateTimeOffset expiresAt = CreatedAt.AddMinutes(minutes);

        // Act
        bool created = PasswordResetToken.TryCreate(
            Guid.NewGuid(),
            ValidHash,
            CreatedAt,
            expiresAt,
            out PasswordResetToken token);

        // Assert
        Assert.That(created, Is.False);
        Assert.That(token.IsValid(), Is.False);
        Assert.That(token.CanBeUsed(CreatedAt), Is.False);
    }

    [Test]
    public void TryCreate_DefaultExpiration_ReturnsFalse()
    {
        // Arrange
        DateTimeOffset expiresAt = default;

        // Act
        bool created = PasswordResetToken.TryCreate(
            Guid.NewGuid(),
            ValidHash,
            CreatedAt,
            expiresAt,
            out PasswordResetToken token);

        // Assert
        Assert.That(created, Is.False);
        Assert.That(token.IsValid(), Is.False);
    }

    [Test]
    public void CanBeUsed_ValidTokenBeforeExpiration_ReturnsTrue()
    {
        // Arrange
        PasswordResetToken token = CreateToken();
        DateTimeOffset now = CreatedAt.AddMinutes(5);

        // Act
        bool canBeUsed = token.CanBeUsed(now);

        // Assert
        Assert.That(token.IsValid(), Is.True);
        Assert.That(token.IsExpired(now), Is.False);
        Assert.That(canBeUsed, Is.True);
    }

    [Test]
    public void CanBeUsed_ExactCreationTime_ReturnsTrue()
    {
        // Arrange
        PasswordResetToken token = CreateToken();

        // Act
        bool canBeUsed = token.CanBeUsed(CreatedAt);

        // Assert
        Assert.That(canBeUsed, Is.True);
    }

    [Test]
    public void CanBeUsed_ImmediatelyBeforeExpiration_ReturnsTrue()
    {
        // Arrange
        PasswordResetToken token = CreateToken();
        DateTimeOffset now = token.ExpiresAt.AddTicks(-1);

        // Act
        bool canBeUsed = token.CanBeUsed(now);

        // Assert
        Assert.That(canBeUsed, Is.True);
        Assert.That(token.IsExpired(now), Is.False);
    }

    [Test]
    public void TryMarkAsUsed_BeforeCreation_DoesNotChangeState()
    {
        // Arrange
        PasswordResetToken token = CreateToken();
        DateTimeOffset now = CreatedAt.AddSeconds(-1);

        // Act
        bool marked = token.TryMarkAsUsed(now);

        // Assert
        Assert.That(marked, Is.False);
        Assert.That(token.CanBeUsed(now), Is.False);
        Assert.That(token.IsUsed, Is.False);
        Assert.That(token.UsedAt, Is.EqualTo(default(DateTimeOffset)));
        Assert.That(token.IsValid(), Is.True);
    }

    [Test]
    public void CanBeUsed_ExactExpirationTime_ReturnsFalse()
    {
        // Arrange
        PasswordResetToken token = CreateToken();
        DateTimeOffset now = token.ExpiresAt;

        // Act
        bool canBeUsed = token.CanBeUsed(now);

        // Assert
        Assert.That(token.IsExpired(now), Is.True);
        Assert.That(canBeUsed, Is.False);
    }

    [Test]
    public void TryMarkAsUsed_ExactExpirationTime_DoesNotChangeState()
    {
        // Arrange
        PasswordResetToken token = CreateToken();

        // Act
        bool marked = token.TryMarkAsUsed(token.ExpiresAt);

        // Assert
        Assert.That(marked, Is.False);
        Assert.That(token.IsUsed, Is.False);
        Assert.That(token.UsedAt, Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public void TryMarkAsUsed_AfterExpiration_DoesNotChangeState()
    {
        // Arrange
        PasswordResetToken token = CreateToken();
        DateTimeOffset now = token.ExpiresAt.AddSeconds(1);

        // Act
        bool marked = token.TryMarkAsUsed(now);

        // Assert
        Assert.That(marked, Is.False);
        Assert.That(token.IsUsed, Is.False);
        Assert.That(token.UsedAt, Is.EqualTo(default(DateTimeOffset)));
        Assert.That(token.IsValid(), Is.True);
    }

    [Test]
    public void TryMarkAsUsed_ValidToken_SetsConsumptionState()
    {
        // Arrange
        PasswordResetToken token = CreateToken();
        DateTimeOffset now = CreatedAt.AddMinutes(5);

        // Act
        bool marked = token.TryMarkAsUsed(now);

        // Assert
        Assert.That(marked, Is.True);
        Assert.That(token.IsUsed, Is.True);
        Assert.That(token.UsedAt, Is.EqualTo(now));
        Assert.That(token.IsValid(), Is.True);
        Assert.That(token.CanBeUsed(now), Is.False);
    }

    [Test]
    public void TryMarkAsUsed_ExactCreationTime_Succeeds()
    {
        // Arrange
        PasswordResetToken token = CreateToken();

        // Act
        bool marked = token.TryMarkAsUsed(CreatedAt);

        // Assert
        Assert.That(marked, Is.True);
        Assert.That(token.IsUsed, Is.True);
        Assert.That(token.UsedAt, Is.EqualTo(CreatedAt));
        Assert.That(token.IsValid(), Is.True);
    }

    [Test]
    public void TryMarkAsUsed_SecondAttempt_PreservesOriginalState()
    {
        // Arrange
        PasswordResetToken token = CreateToken();
        DateTimeOffset firstUse = CreatedAt.AddMinutes(5);
        DateTimeOffset secondUse = CreatedAt.AddMinutes(6);

        // Act
        bool firstResult = token.TryMarkAsUsed(firstUse);
        bool secondResult = token.TryMarkAsUsed(secondUse);

        // Assert
        Assert.That(firstResult, Is.True);
        Assert.That(secondResult, Is.False);
        Assert.That(token.IsUsed, Is.True);
        Assert.That(token.UsedAt, Is.EqualTo(firstUse));
        Assert.That(token.IsValid(), Is.True);
    }

    [Test]
    public void TryMarkAsUsed_DefaultTime_DoesNotChangeState()
    {
        // Arrange
        PasswordResetToken token = CreateToken();

        // Act
        bool marked = token.TryMarkAsUsed(default);

        // Assert
        Assert.That(marked, Is.False);
        Assert.That(token.IsUsed, Is.False);
        Assert.That(token.UsedAt, Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public void TryMarkAsUsed_InvalidToken_ReturnsFalse()
    {
        // Arrange
        bool created = PasswordResetToken.TryCreate(
            Guid.Empty,
            ValidHash,
            CreatedAt,
            CreatedAt.AddMinutes(15),
            out PasswordResetToken token);

        Assert.That(created, Is.False);

        // Act
        bool marked = token.TryMarkAsUsed(CreatedAt);

        // Assert
        Assert.That(marked, Is.False);
        Assert.That(token.IsValid(), Is.False);
        Assert.That(token.IsUsed, Is.False);
        Assert.That(token.UsedAt, Is.EqualTo(default(DateTimeOffset)));
    }
}