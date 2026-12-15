using System;

namespace ShikshaMitra.Academic.StudentAcademic360;

public sealed record StudentProfileLearningTaskDto(Guid Id, string Title, string Type, Guid SubjectId, string SubjectName,
	DateTime AssignedDate, DateTime DueDate, string Status, DateTimeOffset? SubmittedAt,
	string? Description, string? Feedback, decimal? MarksObtained, decimal? TotalMarks);

public sealed record StudentProfileLearningTaskSubjectDto(Guid Id, string Name);
