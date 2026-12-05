using System;
using NUnit.Framework;
using Platform.LabMetadata;

namespace Platform.LabMetadata.Tests
{
    [TestFixture]
    public class LaboratoryMetadataTests
    {
        [Test]
        public void Create_ShouldPreserveLaboratoryId()
        {
            var id = Guid.NewGuid();

            var result = LaboratoryMetadata.Create(
                id,
                "Learn access control",
                LaboratoryDifficulty.Easy,
                LaboratoryType.AccessControl,
                new[] { "security" }
            );

            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value!.LaboratoryId, Is.EqualTo(id));
        }

        [Test]
        public void Create_ShouldRejectInvalidDifficulty()
        {
            var invalidDifficulty = (LaboratoryDifficulty)999;

            var result = LaboratoryMetadata.Create(
                Guid.NewGuid(),
                "Test objective",
                invalidDifficulty,
                LaboratoryType.AccessControl,
                new[] { "security" }
            );

            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
        }

        [Test]
        public void Create_ShouldRejectInvalidType()
        {
            var invalidType = (LaboratoryType)999;

            var result = LaboratoryMetadata.Create(
                Guid.NewGuid(),
                "Test objective",
                LaboratoryDifficulty.Easy,
                invalidType,
                new[] { "security" }
            );

            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
        }

        [Test]
        public void Create_ShouldNormalizeTags()
        {
            var result = LaboratoryMetadata.Create(
                Guid.NewGuid(),
                "Test objective",
                LaboratoryDifficulty.Easy,
                LaboratoryType.AccessControl,
                new[] { " Security ", "MFA", "security", " " }
            );

            Assert.That(result.IsSuccess, Is.True);

            Assert.That(
                result.Value!.Tags,
                Is.EqualTo(new[] { "security", "mfa" })
            );
        }

        [Test]
        public void Create_ShouldRejectEmptyId()
        {
            var result = LaboratoryMetadata.Create(
                Guid.Empty,
                "Test objective",
                LaboratoryDifficulty.Easy,
                LaboratoryType.AccessControl,
                new[] { "security" }
            );

            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
        }

        [Test]
        public void Create_ShouldRejectEmptyObjective()
        {
            var result = LaboratoryMetadata.Create(
                Guid.NewGuid(),
                " ",
                LaboratoryDifficulty.Easy,
                LaboratoryType.AccessControl,
                new[] { "security" }
            );

            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
        }

        [Test]
        public void Create_ShouldRejectNullTags()
        {
            var result = LaboratoryMetadata.Create(
                Guid.NewGuid(),
                "Test objective",
                LaboratoryDifficulty.Easy,
                LaboratoryType.AccessControl,
                null!
            );

            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
        }

        [Test]
        public void Create_ShouldPreserveMaliciousInputAsPlainText()
        {
            var maliciousInput = "<script>alert('XSS')</script>";

            var result = LaboratoryMetadata.Create(
                Guid.NewGuid(),
                maliciousInput,
                LaboratoryDifficulty.Easy,
                LaboratoryType.AccessControl,
                new[] { "security" }
            );

            Assert.That(result.IsSuccess, Is.True);

            Assert.That(
                result.Value!.Objective,
                Is.EqualTo(maliciousInput)
            );
        }
    }
}