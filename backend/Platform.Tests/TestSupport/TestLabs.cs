using Platform.LabVisibility.Domain;

namespace Platform.TestSupport;

// #323: LabPublicContent, PublicTask, TaskAnswerKey i EvaluatorKey se prave preko rezultata.
// Testovi koji samo trebaju ispravne podatke zovu ove metode umesto da svaki ponavlja
// ".RequireSuccess()". Ako test podatak nije validan, test pada odmah sa kodom greške
// (nikad sa tekstom odgovora ili ključa). Testovi koji proveravaju odbijanje pozivaju
// Create direktno i porede Failure.
// Fajl se koristi i u drugim test projektima (Link u .csproj), zato je u imenskom prostoru
// Platform.TestSupport i ne zavisi ni od čega iz Platform.Tests.
public static class TestLabs
{
    public static PublicTask NewTask(
        string taskId,
        int order,
        string prompt,
        IReadOnlyList<string> options) =>
        Require(PublicTask.Create(taskId, order, prompt, options));

    public static TaskAnswerKey NewAnswer(string taskId, string expectedAnswer) =>
        Require(TaskAnswerKey.Create(taskId, expectedAnswer));

    public static LabPublicContent NewLab(
        Guid labId,
        Guid courseId,
        Guid authorId,
        LabVisibilityState state,
        string title,
        string goal,
        IReadOnlyList<PublicTask> tasks) =>
        Require(LabPublicContent.Create(labId, courseId, authorId, state, title, goal, tasks));

    public static EvaluatorKey NewKey(
        LabPublicContent content,
        IReadOnlyList<TaskAnswerKey> answers) =>
        Require(EvaluatorKey.Create(content, answers));

    private static T Require<T>(LabVisibilityResult<T> result) =>
        result.Match(
            value => value,
            code => throw new InvalidOperationException(
                $"Test podatak nije validan: {code}"));
}
