using System.Reflection;
using System.Text.Json;
using NUnit.Framework;
using Platform.LabVisibility.Application.StudentView;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.TestSupport;

namespace Platform.Tests.LabVisibility;

public class LabVisibilityDomainTests
{
    private static LabVisibilityResult<LabPublicContent> TryCreateLab(
        string title = "Test laboratorija",
        string goal = "Test cilj",
        IReadOnlyList<PublicTask>? tasks = null)
    {
        return LabPublicContent.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            LabVisibilityState.Published,
            title,
            goal,
            tasks ?? new[]
            {
                TestLabs.NewTask("T1", 1, "Prvo pitanje", new[] { "A", "B" }),
                TestLabs.NewTask("T2", 2, "Drugo pitanje", Array.Empty<string>())
            });
    }

    private static LabPublicContent CreateLab(
        string title = "Test laboratorija",
        string goal = "Test cilj",
        IReadOnlyList<PublicTask>? tasks = null) =>
        TryCreateLab(title, goal, tasks).RequireSuccess();

    private static void AssertFailure<T>(LabVisibilityResult<T> result, string code) =>
        Assert.That(result, Is.EqualTo(new LabVisibilityResult<T>.Failure(code)));

    [TestCase("")]
    [TestCase("   ")]
    public void CreateLab_EmptyTitle_IsRejected(string title)
    {
        AssertFailure(TryCreateLab(title: title), LabVisibilityErrorCodes.MissingTitle);
    }

    [TestCase("")]
    [TestCase("   ")]
    public void CreateLab_EmptyGoal_IsRejected(string goal)
    {
        AssertFailure(TryCreateLab(goal: goal), LabVisibilityErrorCodes.MissingGoal);
    }

    [Test]
    public void CreateLab_DuplicateTaskId_IsRejected()
    {
        var tasks = new[]
        {
            TestLabs.NewTask("T1", 1, "Prvo pitanje", Array.Empty<string>()),
            TestLabs.NewTask("T1", 2, "Drugo pitanje", Array.Empty<string>())
        };

        AssertFailure(TryCreateLab(tasks: tasks), LabVisibilityErrorCodes.DuplicateTaskId);
    }

    [Test]
    public void CreateLab_TasksHaveDeterministicOrder()
    {
        var tasks = new[]
        {
            TestLabs.NewTask("T3", 2, "Treće pitanje", Array.Empty<string>()),
            TestLabs.NewTask("T2", 1, "Drugo pitanje", Array.Empty<string>()),
            TestLabs.NewTask("T1", 1, "Prvo pitanje", Array.Empty<string>())
        };

        var first = CreateLab(tasks: tasks);
        var second = CreateLab(tasks: tasks.Reverse().ToArray());

        Assert.That(
            first.Tasks.Select(task => task.TaskId),
            Is.EqualTo(new[] { "T1", "T2", "T3" }));

        Assert.That(
            second.Tasks.Select(task => task.TaskId),
            Is.EqualTo(first.Tasks.Select(task => task.TaskId)));
    }

    [Test]
    public void CreateLab_ChangingInputLists_DoesNotChangeContent()
    {
        var options = new List<string> { "A", "B" };
        var tasks = new List<PublicTask>
        {
            TestLabs.NewTask("T1", 1, "Pitanje", options)
        };

        var content = CreateLab(tasks: tasks);

        options[0] = "Izmenjeno";
        tasks.Clear();

        Assert.That(content.Tasks, Has.Count.EqualTo(1));
        Assert.That(content.Tasks[0].Options, Is.EqualTo(new[] { "A", "B" }));
    }

    [Test]
    public void CreateKey_CompleteKey_IsAcceptedAndOrdered()
    {
        var content = CreateLab();

        var key = EvaluatorKey.Create(content, new[]
        {
            TestLabs.NewAnswer("T2", "Drugi odgovor"),
            TestLabs.NewAnswer("T1", "Prvi odgovor")
        }).RequireSuccess();

        Assert.That(key.LabId, Is.EqualTo(content.LabId));
        Assert.That(
            key.Answers.Select(answer => answer.TaskId),
            Is.EqualTo(new[] { "T1", "T2" }));
        Assert.That(key.Answers[0].ExpectedAnswer, Is.EqualTo("Prvi odgovor"));
        Assert.That(key.Answers[1].ExpectedAnswer, Is.EqualTo("Drugi odgovor"));
    }

    [Test]
    public void CreateKey_IncompleteKey_IsRejected()
    {
        var content = CreateLab();

        AssertFailure(
            EvaluatorKey.Create(content, new[]
            {
                TestLabs.NewAnswer("T1", "Odgovor")
            }),
            LabVisibilityErrorCodes.MissingTask);
    }

    [Test]
    public void CreateKey_UnknownTaskId_IsRejected()
    {
        var content = CreateLab();

        AssertFailure(
            EvaluatorKey.Create(content, new[]
            {
                TestLabs.NewAnswer("T1", "Prvi odgovor"),
                TestLabs.NewAnswer("T3", "Nepoznat zadatak")
            }),
            LabVisibilityErrorCodes.UnknownTask);
    }

    [Test]
    public void CreateKey_DuplicateAnswer_IsRejected()
    {
        var content = CreateLab();

        AssertFailure(
            EvaluatorKey.Create(content, new[]
            {
                TestLabs.NewAnswer("T1", "Prvi odgovor"),
                TestLabs.NewAnswer("T1", "Duplikat"),
                TestLabs.NewAnswer("T2", "Drugi odgovor")
            }),
            LabVisibilityErrorCodes.DuplicateTask);
    }

    [Test]
    public void CreateKey_ChangingInputList_DoesNotChangeKey()
    {
        var answers = new List<TaskAnswerKey>
        {
            TestLabs.NewAnswer("T1", "Prvi odgovor"),
            TestLabs.NewAnswer("T2", "Drugi odgovor")
        };

        var key = EvaluatorKey.Create(CreateLab(), answers).RequireSuccess();

        answers.Clear();

        Assert.That(key.Answers, Has.Count.EqualTo(2));
    }

    [Test]
    public void Answer_AtLengthLimit_IsAccepted()
    {
        var value = new string('x', TaskAnswerKey.MaxExpectedAnswerLength);
        var answer = TaskAnswerKey.Create("T1", value).RequireSuccess();

        Assert.That(answer.ExpectedAnswer, Is.EqualTo(value));
    }

    [Test]
    public void Answer_OverLengthLimit_IsRejectedWithoutEchoingValue()
    {
        const string marker = "secret-marker";
        var value = marker.PadRight(TaskAnswerKey.MaxExpectedAnswerLength + 1, 'x');

        var result = TaskAnswerKey.Create("T1", value);

        AssertFailure(result, LabVisibilityErrorCodes.AnswerTooLong);
        Assert.That(result.ToString(), Does.Not.Contain(marker));
    }

    [Test]
    public void ToString_DoesNotExposeAnswers()
    {
        const string secret = "SECRET-ANSWER-4729";
        var answer = TestLabs.NewAnswer("T1", secret);
        var key = EvaluatorKey.Create(CreateLab(), new[]
        {
            answer,
            TestLabs.NewAnswer("T2", "Drugi tajni odgovor")
        }).RequireSuccess();

        Assert.That(answer.ToString(), Does.Contain("[REDACTED]"));
        Assert.That(answer.ToString(), Does.Not.Contain(secret));
        Assert.That(key.ToString(), Does.Contain("[REDACTED]"));
        Assert.That(key.ToString(), Does.Not.Contain(secret));
        Assert.That(key.ToString(), Does.Not.Contain("Drugi tajni odgovor"));
    }

    [Test]
    public void Project_CopiesAllPublicContent()
    {
        var content = CreateLab();

        var view = StudentViewProjector.Project(content).RequireSuccess();

        Assert.That(view.LabId, Is.EqualTo(content.LabId));
        Assert.That(view.Title, Is.EqualTo(content.Title));
        Assert.That(view.Goal, Is.EqualTo(content.Goal));
        Assert.That(view.Tasks.Count, Is.EqualTo(content.Tasks.Count));

        for (var i = 0; i < content.Tasks.Count; i++)
        {
            Assert.That(view.Tasks[i].TaskId, Is.EqualTo(content.Tasks[i].TaskId));
            Assert.That(view.Tasks[i].Order, Is.EqualTo(content.Tasks[i].Order));
            Assert.That(view.Tasks[i].Prompt, Is.EqualTo(content.Tasks[i].Prompt));
            Assert.That(view.Tasks[i].Options, Is.EqualTo(content.Tasks[i].Options));
        }
    }

    [Test]
    public void StudentView_Reflection_ContainsOnlyApprovedPublicProperties()
    {
        var labProperties = typeof(StudentLabView)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name);

        var taskProperties = typeof(StudentTaskView)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name);

        Assert.That(labProperties, Is.EquivalentTo(new[]
        {
            "LabId", "Title", "Goal", "Tasks"
        }));

        Assert.That(taskProperties, Is.EquivalentTo(new[]
        {
            "TaskId", "Order", "Prompt", "Options"
        }));

        // Provera obuhvata i privatna polja, uključujući backing fields.
        foreach (var type in new[] { typeof(StudentLabView), typeof(StudentTaskView) })
        {
            var fields = type.GetFields(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

            foreach (var field in fields)
            {
                Assert.That(
                    field.Name.Contains("answer", StringComparison.OrdinalIgnoreCase),
                    Is.False, $"Nedozvoljeno polje: {field.Name}");

                Assert.That(
                    field.Name.Contains("key", StringComparison.OrdinalIgnoreCase),
                    Is.False, $"Nedozvoljeno polje: {field.Name}");

                Assert.That(field.FieldType, Is.Not.EqualTo(typeof(EvaluatorKey)));
                Assert.That(field.FieldType, Is.Not.EqualTo(typeof(TaskAnswerKey)));
            }
        }
    }

    [Test]
    public void EvaluatorKeyJson_OmitsAnswersFromDomainObjectsAndDatabaseRow()
    {
        const string secret = "B09_PRIVATE_ANSWER_MARKER";
        var lab = CreateLab();
        var answer = TestLabs.NewAnswer("T1", secret);
        var key = EvaluatorKey.Create(lab, new[]
        {
            answer,
            TestLabs.NewAnswer("T2", secret)
        }).RequireSuccess();

        var row = new EvaluatorKeyRow
        {
            LabId = lab.LabId,
            TaskId = answer.TaskId,
            ExpectedAnswer = secret
        };

        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var keyJson = JsonSerializer.SerializeToElement(key, options);
        var answerJson = JsonSerializer.SerializeToElement(answer, options);
        var rowJson = JsonSerializer.SerializeToElement(row, options);

        Assert.Multiple(() =>
        {
            Assert.That(keyJson.EnumerateObject().Select(p => p.Name),
                Is.EquivalentTo(new[] { "labId" }));
            Assert.That(answerJson.EnumerateObject().Select(p => p.Name),
                Is.EquivalentTo(new[] { "taskId" }));
            Assert.That(rowJson.EnumerateObject().Select(p => p.Name),
                Is.EquivalentTo(new[] { "labId", "taskId" }));

            foreach (var json in new[] { keyJson, answerJson, rowJson })
                Assert.That(json.GetRawText(), Does.Not.Contain(secret));
        });
    }

    [Test]
    public void StudentView_JsonContainsOnlyPublicData()
    {
        var view = StudentViewProjector.Project(CreateLab()).RequireSuccess();
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(view));

        Assert.That(
            json.RootElement.EnumerateObject().Select(property => property.Name),
            Is.EquivalentTo(new[] { "LabId", "Title", "Goal", "Tasks" }));

        foreach (var task in json.RootElement.GetProperty("Tasks").EnumerateArray())
        {
            Assert.That(
                task.EnumerateObject().Select(property => property.Name),
                Is.EquivalentTo(new[] { "TaskId", "Order", "Prompt", "Options" }));
        }
    }

    [Test]
    public void Project_NullContent_IsRejected()
    {
        var result = StudentViewProjector.Project(null);

        Assert.That(result, Is.EqualTo(
            new LabVisibilityResult<StudentLabView>.Failure(LabVisibilityErrorCodes.LabNotFound)));
    }
}