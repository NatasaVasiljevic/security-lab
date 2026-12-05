namespace Platform.LabVisibility.Domain;

// Tačni odgovori ostaju na serveru, odvojeni od javnog sadržaja.
public sealed record EvaluatorKey
{
    public Guid LabId { get; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<TaskAnswerKey> Answers { get; }

    private EvaluatorKey(
        Guid labId,
        IReadOnlyList<TaskAnswerKey> answers)
    {
        LabId = labId;
        Answers = answers;
    }

    public static LabVisibilityResult<EvaluatorKey> Create(
        LabPublicContent content,
        IReadOnlyList<TaskAnswerKey> answers)
    {
        if (content is null)
            return new LabVisibilityResult<EvaluatorKey>.Failure(LabVisibilityErrorCodes.LabNotFound);

        if (answers is null)
            return new LabVisibilityResult<EvaluatorKey>.Failure(LabVisibilityErrorCodes.MissingTask);

        var knownTaskIds = new HashSet<string>(
            content.Tasks.Select(task => task.TaskId),
            StringComparer.Ordinal);

        var answersByTaskId =
            new Dictionary<string, TaskAnswerKey>(StringComparer.Ordinal);

        foreach (var answer in answers)
        {
            if (answer is null || !knownTaskIds.Contains(answer.TaskId))
                return new LabVisibilityResult<EvaluatorKey>.Failure(LabVisibilityErrorCodes.UnknownTask);

            if (!answersByTaskId.TryAdd(answer.TaskId, answer))
                return new LabVisibilityResult<EvaluatorKey>.Failure(LabVisibilityErrorCodes.DuplicateTask);
        }

        if (answersByTaskId.Count != knownTaskIds.Count)
            return new LabVisibilityResult<EvaluatorKey>.Failure(LabVisibilityErrorCodes.MissingTask);

        // Odgovori prate isti redosled kao javni zadaci.
        var orderedAnswers = content.Tasks
            .Select(task => answersByTaskId[task.TaskId])
            .ToArray();

        var key = new EvaluatorKey(content.LabId, Array.AsReadOnly(orderedAnswers));
        return new LabVisibilityResult<EvaluatorKey>.Success(key);
    }

    public override string ToString()
    {
        return "EvaluatorKey { Answers = [REDACTED] }";
    }
}

public sealed record TaskAnswerKey
{
    public const int MaxExpectedAnswerLength = 4096;

    public string TaskId { get; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string ExpectedAnswer { get; }

    private TaskAnswerKey(string taskId, string expectedAnswer)
    {
        TaskId = taskId;
        ExpectedAnswer = expectedAnswer;
    }

    public static LabVisibilityResult<TaskAnswerKey> Create(string taskId, string expectedAnswer)
    {
        if (string.IsNullOrWhiteSpace(taskId))
            return new LabVisibilityResult<TaskAnswerKey>.Failure(LabVisibilityErrorCodes.UnknownTask);

        if (string.IsNullOrWhiteSpace(expectedAnswer))
            return new LabVisibilityResult<TaskAnswerKey>.Failure(LabVisibilityErrorCodes.EmptyAnswer);

        if (expectedAnswer.Length > MaxExpectedAnswerLength)
            return new LabVisibilityResult<TaskAnswerKey>.Failure(LabVisibilityErrorCodes.AnswerTooLong);

        // Čuvamo originalni odgovor: razmaci mogu biti deo rešenja.
        var answer = new TaskAnswerKey(taskId.Trim(), expectedAnswer);
        return new LabVisibilityResult<TaskAnswerKey>.Success(answer);
    }

    public override string ToString()
    {
        return "TaskAnswerKey { ExpectedAnswer = [REDACTED] }";
    }
}