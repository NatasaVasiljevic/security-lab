namespace Platform.LabVisibility.Domain;

// Sadrži samo podatke koje student sme da vidi.
public sealed record LabPublicContent
{
    public Guid LabId { get; }
    public Guid CourseId { get; }
    public Guid AuthorId { get; }
    public LabVisibilityState State { get; }
    public string Title { get; }
    public string Goal { get; }
    public IReadOnlyList<PublicTask> Tasks { get; }

    private LabPublicContent(
        Guid labId,
        Guid courseId,
        Guid authorId,
        LabVisibilityState state,
        string title,
        string goal,
        IReadOnlyList<PublicTask> tasks)
    {
        LabId = labId;
        CourseId = courseId;
        AuthorId = authorId;
        State = state;
        Title = title;
        Goal = goal;
        Tasks = tasks;
    }

    public static LabVisibilityResult<LabPublicContent> Create(
        Guid labId,
        Guid courseId,
        Guid authorId,
        LabVisibilityState state,
        string title,
        string goal,
        IReadOnlyList<PublicTask> tasks)
    {
        if (labId == Guid.Empty)
            return new LabVisibilityResult<LabPublicContent>.Failure(LabVisibilityErrorCodes.MissingLabId);

        if (courseId == Guid.Empty)
            return new LabVisibilityResult<LabPublicContent>.Failure(LabVisibilityErrorCodes.MissingCourseId);

        if (authorId == Guid.Empty)
            return new LabVisibilityResult<LabPublicContent>.Failure(LabVisibilityErrorCodes.MissingAuthorId);

        if (!Enum.IsDefined(state))
            return new LabVisibilityResult<LabPublicContent>.Failure(LabVisibilityErrorCodes.UnknownState);

        if (string.IsNullOrWhiteSpace(title))
            return new LabVisibilityResult<LabPublicContent>.Failure(LabVisibilityErrorCodes.MissingTitle);

        if (string.IsNullOrWhiteSpace(goal))
            return new LabVisibilityResult<LabPublicContent>.Failure(LabVisibilityErrorCodes.MissingGoal);

        if (tasks is null)
            return new LabVisibilityResult<LabPublicContent>.Failure(LabVisibilityErrorCodes.InvalidTask);

        var taskIds = new HashSet<string>(StringComparer.Ordinal);
        var taskCopies = new List<PublicTask>();

        foreach (var task in tasks)
        {
            if (task is null)
                return new LabVisibilityResult<LabPublicContent>.Failure(LabVisibilityErrorCodes.InvalidTask);

            if (!taskIds.Add(task.TaskId))
                return new LabVisibilityResult<LabPublicContent>.Failure(LabVisibilityErrorCodes.DuplicateTaskId);

            taskCopies.Add(task);
        }

        // Ako je Order isti, TaskId obezbeđuje deterministički redosled.
        var orderedTasks = taskCopies
            .OrderBy(task => task.Order)
            .ThenBy(task => task.TaskId, StringComparer.Ordinal)
            .ToArray();

        var content = new LabPublicContent(
            labId,
            courseId,
            authorId,
            state,
            title.Trim(),
            goal.Trim(),
            Array.AsReadOnly(orderedTasks));

        return new LabVisibilityResult<LabPublicContent>.Success(content);
    }
}

// Javni tekst zadatka i ponuđene opcije, bez tačnog odgovora.
public sealed record PublicTask
{
    public string TaskId { get; }
    public int Order { get; }
    public string Prompt { get; }
    public IReadOnlyList<string> Options { get; }

    private PublicTask(string taskId, int order, string prompt, IReadOnlyList<string> options)
    {
        TaskId = taskId;
        Order = order;
        Prompt = prompt;
        Options = options;
    }

    public static LabVisibilityResult<PublicTask> Create(
        string taskId,
        int order,
        string prompt,
        IReadOnlyList<string> options)
    {
        if (string.IsNullOrWhiteSpace(taskId))
            return new LabVisibilityResult<PublicTask>.Failure(LabVisibilityErrorCodes.MissingTaskId);

        if (order < 0)
            return new LabVisibilityResult<PublicTask>.Failure(LabVisibilityErrorCodes.NegativeTaskOrder);

        if (string.IsNullOrWhiteSpace(prompt))
            return new LabVisibilityResult<PublicTask>.Failure(LabVisibilityErrorCodes.MissingTaskText);

        if (options is null)
            return new LabVisibilityResult<PublicTask>.Failure(LabVisibilityErrorCodes.EmptyOption);

        var optionCopies = new List<string>();
        foreach (var option in options)
        {
            if (string.IsNullOrWhiteSpace(option))
                return new LabVisibilityResult<PublicTask>.Failure(LabVisibilityErrorCodes.EmptyOption);

            optionCopies.Add(option);
        }

        var task = new PublicTask(
            taskId.Trim(),
            order,
            prompt.Trim(),
            Array.AsReadOnly(optionCopies.ToArray()));

        return new LabVisibilityResult<PublicTask>.Success(task);
    }
}