using Platform.LabVisibility.Domain;

namespace Platform.LabVisibility.Application.StudentView;

public static class StudentViewProjector
{
	public static LabVisibilityResult<StudentLabView> Project(LabPublicContent? content)
	{
		if (content is null)
			return new LabVisibilityResult<StudentLabView>.Failure(LabVisibilityErrorCodes.LabNotFound);

		var tasks = content.Tasks
			.Select(task => new StudentTaskView(
				task.TaskId,
				task.Order,
				task.Prompt,
				Array.AsReadOnly(task.Options.ToArray())))
			.ToArray();

		var view = new StudentLabView(
			content.LabId,
			content.Title,
			content.Goal,
			Array.AsReadOnly(tasks));

		return new LabVisibilityResult<StudentLabView>.Success(view);
	}
}