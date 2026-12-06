using NUnit.Framework;
using Platform.Identity.Models;
using Platform.Identity.Services;

namespace Platform.Identity.Tests;

[TestFixture]
[Category("IDN-09")]
public sealed class BackupCodeRecordTests
{
    private static readonly DateTimeOffset CreatedAt =
        new(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);

    private const string ValidCodeHash =
        "9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08";

    [Test]
    public void TryCreate_WithValidData_CreatesRecord()
    {
        Guid userId = Guid.NewGuid();

        bool created = BackupCodeRecord.TryCreate(
            userId,
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord record);

        Assert.That(created, Is.True);
        Assert.That(record.IsValid(), Is.True);
        Assert.That(record.Id, Is.Not.EqualTo(Guid.Empty));
        Assert.That(record.UserId, Is.EqualTo(userId));
        Assert.That(record.CodeHash, Is.EqualTo(ValidCodeHash));
        Assert.That(record.CreatedAt, Is.EqualTo(CreatedAt));
        Assert.That(record.IsUsed, Is.False);
        Assert.That(record.UsedAt, Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public void TryCreate_WithEmptyUserId_ReturnsFalse()
    {
        bool created = BackupCodeRecord.TryCreate(
            Guid.Empty,
            ValidCodeHash,
            CreatedAt,
            out _);

        Assert.That(created, Is.False);
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("   ")]
    public void TryCreate_WithInvalidCodeHash_ReturnsFalse(
        string codeHash)
    {
        bool created = BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            codeHash,
            CreatedAt,
            out _);

        Assert.That(created, Is.False);
    }

    [Test]
    public void TryCreate_WithDefaultCreatedAt_ReturnsFalse()
    {
        bool created = BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            ValidCodeHash,
            default,
            out _);

        Assert.That(created, Is.False);
    }

    [Test]
    public void CanBeUsed_BeforeCreationTime_ReturnsFalse()
    {
        BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord record);

        bool canBeUsed =
            record.CanBeUsed(CreatedAt.AddSeconds(-1));

        Assert.That(canBeUsed, Is.False);
    }

    [Test]
    public void CanBeUsed_AfterCreationTime_ReturnsTrue()
    {
        BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord record);

        bool canBeUsed =
            record.CanBeUsed(CreatedAt.AddMinutes(1));

        Assert.That(canBeUsed, Is.True);
    }

    [Test]
    public void TryMarkAsUsed_FirstAttempt_Succeeds()
    {
        BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord record);

        DateTimeOffset usedAt = CreatedAt.AddMinutes(5);

        bool result = record.TryMarkAsUsed(usedAt);

        Assert.That(result, Is.True);
        Assert.That(record.IsUsed, Is.True);
        Assert.That(record.UsedAt, Is.EqualTo(usedAt));
        Assert.That(record.CanBeUsed(usedAt), Is.False);
    }

    [Test]
    public void TryMarkAsUsed_SecondAttempt_ReturnsFalse()
    {
        BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord record);

        DateTimeOffset firstUse = CreatedAt.AddMinutes(5);
        DateTimeOffset secondUse = CreatedAt.AddMinutes(10);

        bool firstResult = record.TryMarkAsUsed(firstUse);
        bool secondResult = record.TryMarkAsUsed(secondUse);

        Assert.That(firstResult, Is.True);
        Assert.That(secondResult, Is.False);
        Assert.That(record.IsUsed, Is.True);
        Assert.That(record.UsedAt, Is.EqualTo(firstUse));
    }

    [Test]
    public void TryMarkAsUsed_BeforeCreation_DoesNotChangeState()
    {
        BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord record);

        bool result =
            record.TryMarkAsUsed(CreatedAt.AddSeconds(-1));

        Assert.That(result, Is.False);
        Assert.That(record.IsUsed, Is.False);
        Assert.That(
            record.UsedAt,
            Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public void DifferentRecords_HaveIndependentUsageStates()
    {
        Guid userId = Guid.NewGuid();

        BackupCodeRecord.TryCreate(
            userId,
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord firstRecord);

        BackupCodeRecord.TryCreate(
            userId,
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord secondRecord);

        firstRecord.TryMarkAsUsed(CreatedAt.AddMinutes(1));

        Assert.That(firstRecord.Id, Is.Not.EqualTo(secondRecord.Id));
        Assert.That(firstRecord.IsUsed, Is.True);
        Assert.That(secondRecord.IsUsed, Is.False);
    }

    [Test]
    public void TryCreate_WithPlaintextCode_ReturnsFalse()
    {
        bool created = BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            "123456",
            CreatedAt,
            out _);

        Assert.That(created, Is.False);
    }

    [Test]
    public void TryCreate_WithNonHexadecimalHash_ReturnsFalse()
    {
        string invalidHash = new string('z', 64);

        bool created = BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            invalidHash,
            CreatedAt,
            out _);

        Assert.That(created, Is.False);
    }

    [TestCase(63)]
    [TestCase(65)]
    public void TryCreate_WithWrongHashLength_ReturnsFalse(int length)
    {
        bool created = BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            new string('A', length),
            CreatedAt,
            out BackupCodeRecord record);

        Assert.That(created, Is.False);
        Assert.That(record.IsValid(), Is.False);
    }

    [TestCase('a')]
    [TestCase('f')]
    [TestCase('G')]
    [TestCase('-')]
    [TestCase('\u0000')]
    [TestCase('\u0009')]
    [TestCase('\u000A')]
    [TestCase('\u000D')]
    [TestCase('\u0020')]
    [TestCase('\u00A0')]
    [TestCase('\u0660')]
    [TestCase('\u200B')]
    [TestCase('\u202E')]
    [TestCase('\uFF10')]
    [TestCase('\uFF21')]
    public void TryCreate_WithNonCanonicalHashCharacter_ReturnsFalse(
        char invalidCharacter)
    {
        foreach (int position in new[] { 0, 31, 63 })
        {
            char[] characters = ValidCodeHash.ToCharArray();
            characters[position] = invalidCharacter;

            bool created = BackupCodeRecord.TryCreate(
                Guid.NewGuid(),
                new string(characters),
                CreatedAt,
                out BackupCodeRecord record);

            Assert.That(created, Is.False);
            Assert.That(record.IsValid(), Is.False);
        }
    }

    [Test]
    public void TryCreate_WithLowercaseHash_ReturnsFalse()
    {
        bool created = BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            ValidCodeHash.ToLowerInvariant(),
            CreatedAt,
            out BackupCodeRecord record);

        Assert.That(created, Is.False);
        Assert.That(record.IsValid(), Is.False);
    }

    [Test]
    public void TryCreate_WithGeneratorHash_CreatesValidRecord()
    {
        BackupCodeGenerator generator = new();
        string code = generator.GenerateCode();

        Assert.That(generator.TryComputeHash(code, out string hash), Is.True);

        Guid userId = Guid.NewGuid();
        bool created = BackupCodeRecord.TryCreate(
            userId,
            hash,
            CreatedAt,
            out BackupCodeRecord record);

        Assert.That(created, Is.True);
        Assert.That(record.IsValid(), Is.True);
        Assert.That(record.UserId, Is.EqualTo(userId));
        Assert.That(record.CodeHash, Is.EqualTo(hash));
        Assert.That(record.CodeHash, Does.Match("^[0-9A-F]{64}$"));
        Assert.That(record.CodeHash, Is.Not.EqualTo(code));
    }

    [Test]
    public void TryCreate_FailedCreation_ReturnsUnusableRecord()
    {
        bool created = BackupCodeRecord.TryCreate(
            Guid.Empty,
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord record);

        Assert.That(created, Is.False);
        Assert.That(record.IsValid(), Is.False);
        Assert.That(record.CanBeUsed(CreatedAt), Is.False);
        Assert.That(record.TryMarkAsUsed(CreatedAt), Is.False);
        Assert.That(record.Id, Is.EqualTo(Guid.Empty));
        Assert.That(record.UserId, Is.EqualTo(Guid.Empty));
        Assert.That(record.CodeHash, Is.Empty);
        Assert.That(record.CreatedAt, Is.EqualTo(default(DateTimeOffset)));
        Assert.That(record.IsUsed, Is.False);
        Assert.That(record.UsedAt, Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public void TryMarkAsUsed_DefaultTime_DoesNotChangeState()
    {
        Assert.That(BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord record), Is.True);

        Assert.That(record.CanBeUsed(default), Is.False);
        Assert.That(record.TryMarkAsUsed(default), Is.False);
        Assert.That(record.IsValid(), Is.True);
        Assert.That(record.IsUsed, Is.False);
        Assert.That(record.UsedAt, Is.EqualTo(default(DateTimeOffset)));
    }

    [TestCase(0)]
    [TestCase(120)]
    [TestCase(-300)]
    public void TryMarkAsUsed_AtCreationInstant_Succeeds(int offsetMinutes)
    {
        Assert.That(BackupCodeRecord.TryCreate(
            Guid.NewGuid(),
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord record), Is.True);

        DateTimeOffset sameInstant =
            CreatedAt.ToOffset(TimeSpan.FromMinutes(offsetMinutes));

        Assert.That(record.CanBeUsed(sameInstant), Is.True);
        Assert.That(record.TryMarkAsUsed(sameInstant), Is.True);
        Assert.That(record.IsValid(), Is.True);
        Assert.That(record.IsUsed, Is.True);
        Assert.That(record.UsedAt, Is.EqualTo(CreatedAt));
        Assert.That(record.CanBeUsed(sameInstant), Is.False);
    }

    [Test]
    public void TryMarkAsUsed_ReplayAtEarlierTime_PreservesOriginalState()
    {
        Guid userId = Guid.NewGuid();
        Assert.That(BackupCodeRecord.TryCreate(
            userId,
            ValidCodeHash,
            CreatedAt,
            out BackupCodeRecord record), Is.True);

        Guid recordId = record.Id;
        DateTimeOffset firstUse = CreatedAt.AddMinutes(5);

        Assert.That(record.TryMarkAsUsed(firstUse), Is.True);
        Assert.That(record.TryMarkAsUsed(CreatedAt), Is.False);

        Assert.That(record.IsValid(), Is.True);
        Assert.That(record.Id, Is.EqualTo(recordId));
        Assert.That(record.UserId, Is.EqualTo(userId));
        Assert.That(record.CodeHash, Is.EqualTo(ValidCodeHash));
        Assert.That(record.CreatedAt, Is.EqualTo(CreatedAt));
        Assert.That(record.IsUsed, Is.True);
        Assert.That(record.UsedAt, Is.EqualTo(firstUse));
    }
}
