using System;
using System.Collections.Generic;
using System.Linq;

namespace Platform.LabMetadata
{
    public class LaboratoryMetadata
    {
        // Referenca na postojecu laboratoriju iz LAB-01.
        // LAB-02 ne generise novi identitet.
        public Guid LaboratoryId { get; }

        public string Objective { get; private set; }
        public LaboratoryDifficulty Difficulty { get; private set; }
        public LaboratoryType Type { get; private set; }
        public IReadOnlyList<string> Tags { get; private set; }

        private LaboratoryMetadata(
            Guid laboratoryId,
            string objective,
            LaboratoryDifficulty difficulty,
            LaboratoryType type,
            IEnumerable<string> tags)
        {
            LaboratoryId = laboratoryId;
            Objective = objective.Trim();
            Difficulty = difficulty;
            Type = type;

            Tags = Array.AsReadOnly(
                tags
                    .Where(tag => !string.IsNullOrWhiteSpace(tag))
                    .Select(tag => tag.Trim().ToLowerInvariant())
                    .Distinct()
                    .ToArray()
            );
        }

        public static LaboratoryMetadataResult Create(
     Guid laboratoryId,
     string? objective,
     LaboratoryDifficulty difficulty,
     LaboratoryType type,
     IEnumerable<string>? tags)
        {
            return Build(
                laboratoryId, objective, difficulty,
                type, tags, enforceTagLimits: true);
        }

        public static LaboratoryMetadataResult Restore(
            Guid laboratoryId,
            string? objective,
            LaboratoryDifficulty difficulty,
            LaboratoryType type,
            IEnumerable<string>? tags)
        {
            return Build(
                laboratoryId, objective, difficulty,
                type, tags, enforceTagLimits: false);
        }

        private static LaboratoryMetadataResult Build(
            Guid laboratoryId,
            string? objective,
            LaboratoryDifficulty difficulty,
            LaboratoryType type,
            IEnumerable<string>? tags,
            bool enforceTagLimits)
        {
            var tagList = tags?.ToArray();

            var validator = new LaboratoryMetadataValidator();

            var validation = validator.Validate(
                laboratoryId,
                objective,
                difficulty,
                type,
                tagList,
                enforceTagLimits);

            if (!validation.IsValid)
            {
                return LaboratoryMetadataResult.Failure(validation);
            }

            var metadata = new LaboratoryMetadata(
                laboratoryId,
                objective!,
                difficulty,
                type,
                tagList!);

            return LaboratoryMetadataResult.Success(
                metadata,
                validation);
        }
    }
}