using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using ShikshaMitra.Academic.StudentAcademic360;

namespace ShikshaMitra.Students.Records;

public class StudentProfileAcademicPageInput
{
	[Range(1, int.MaxValue)]
	public int PageNumber { get; set; } = 1;

	[Range(1, 100)]
	public int PageSize { get; set; } = 20;

	[StringLength(30)]
	public string? Status { get; set; }

	public Guid? SubjectId { get; set; }
}

public class StudentProfileExamPageInput : StudentProfileAcademicPageInput
{
	public StudentProfileExamPageInput() => PageSize = 10;

	[StringLength(120)]
	public string? Search { get; set; }
}

public record StudentProfileAcademicResponse(Guid StudentId, Guid AcademicYearId, string Availability);

public record StudentProfileAcademicList<T>(Guid StudentId, Guid AcademicYearId, string Availability,
	IReadOnlyList<T> Items) : StudentProfileAcademicResponse(StudentId, AcademicYearId, Availability);

public record StudentProfileAcademicPage<T>(Guid StudentId, Guid AcademicYearId, string Availability,
	IReadOnlyList<T> Items, int TotalCount, int PageNumber, int PageSize)
	: StudentProfileAcademicList<T>(StudentId, AcademicYearId, Availability, Items);

public sealed record StudentProfileLearningTaskPage(Guid StudentId, Guid AcademicYearId, string Availability,
	IReadOnlyList<StudentProfileLearningTaskDto> Items, int TotalCount, int PageNumber, int PageSize,
	IReadOnlyList<StudentProfileLearningTaskSubjectDto> Subjects)
	: StudentProfileAcademicPage<StudentProfileLearningTaskDto>(StudentId, AcademicYearId, Availability, Items,
		TotalCount, PageNumber, PageSize);

public sealed record StudentProfileAcademicDetail<T>(Guid StudentId, Guid AcademicYearId, string Availability,
	T? Item) : StudentProfileAcademicResponse(StudentId, AcademicYearId, Availability) where T : class;

public sealed record StudentProfileTimetable(Guid StudentId, Guid AcademicYearId, string Availability,
	IReadOnlyList<StudentProfileTimetablePeriod> Periods)
	: StudentProfileAcademicResponse(StudentId, AcademicYearId, Availability);

public sealed record StudentProfileTimetablePeriod(string Day, TimeOnly StartTime, TimeOnly EndTime, bool IsBreak,
	Guid? SubjectId = null, string? SubjectName = null, string? SubjectColor = null,
	string? TeacherName = null, string? RoomName = null);
