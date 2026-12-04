namespace Platform.Api.Modules.Laboratories.Domain;

public sealed class Laboratory
{
    public const int MaxTitleLength = 200;
    public Guid Id { get; }
    public Guid CourseId { get; }
    public string Title { get; private set; }
    public LabStatus Status { get; }
    public Guid CreatedBy { get; }
    public DateTimeOffset CreatedAt { get; }

    private Laboratory(Guid id, Guid courseId, string title, LabStatus status, Guid createdBy, DateTimeOffset createdAt)
    {
        Id = id;
        CourseId = courseId;
        Title = title;
        Status = status;
        CreatedBy = createdBy;
        CreatedAt = createdAt.ToUniversalTime();
    }

    public static LaboratoryResult Create(Guid courseId, string? title, Guid createdBy, TimeProvider? timeProvider = null) =>
        Rehydrate(Guid.NewGuid(), courseId, title, LabStatus.Draft, createdBy,
            (timeProvider ?? TimeProvider.System).GetUtcNow());

    // Trusted storage adapter, not direct mapping of a client creation request.
    public static LaboratoryResult Rehydrate(Guid id, Guid courseId, string? title, LabStatus status, Guid createdBy, DateTimeOffset createdAt)
    {
        if (courseId == Guid.Empty) return LaboratoryResult.Failure(LaboratoryError.EmptyCourseId);
        return Restore(id, courseId, title, status, createdBy, createdAt);
    }

    // Legacy rows remain inaccessible under course/resource policies.
    public static LaboratoryResult Rehydrate(Guid id, string? title, LabStatus status, Guid createdBy, DateTimeOffset createdAt) =>
        Restore(id, Guid.Empty, title, status, createdBy, createdAt);

    private static LaboratoryResult Restore(Guid id, Guid courseId, string? title, LabStatus status, Guid createdBy, DateTimeOffset createdAt)
    {
        if (id == Guid.Empty) return LaboratoryResult.Failure(LaboratoryError.EmptyId);
        if (createdBy == Guid.Empty) return LaboratoryResult.Failure(LaboratoryError.EmptyCreatorId);
        if (!Enum.IsDefined(status)) return LaboratoryResult.Failure(LaboratoryError.InvalidStatus);
        if (createdAt == default) return LaboratoryResult.Failure(LaboratoryError.MissingCreationTime);
        LaboratoryError? error = ValidateTitle(title);
        return error is { } invalid
            ? LaboratoryResult.Failure(invalid)
            : LaboratoryResult.Success(new Laboratory(id, courseId, title!.Trim(), status, createdBy, createdAt));
    }

    public LaboratoryResult Rename(string? title)
    {
        LaboratoryError? error = ValidateTitle(title);
        if (error is { } invalid) return LaboratoryResult.Failure(invalid);
        Title = title!.Trim();
        return LaboratoryResult.Success(this);
    }

    private static LaboratoryError? ValidateTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return LaboratoryError.EmptyTitle;
        return title.Trim().Length > MaxTitleLength ? LaboratoryError.TitleTooLong : null;
    }
}
