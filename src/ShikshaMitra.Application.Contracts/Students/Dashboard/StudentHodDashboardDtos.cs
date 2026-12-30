using System;
using System.Collections.Generic;

namespace ShikshaMitra.Students.Dashboard;

public sealed class StudentHodDashboardDto
{
	public string? DepartmentName { get; init; }
	public DateOnly SchoolToday { get; init; }
	public DateOnly Date { get; init; }
	public bool CanViewAttendance { get; init; }
	public bool CanViewProgress { get; init; }
	public bool CanViewEvaluations { get; init; }
	public string AttendanceAvailability { get; init; } = "available";
	public IReadOnlyList<StudentHodDashboardPathDto> Options { get; init; } = [];
	public IReadOnlyList<StudentHodDashboardRowDto> Rows { get; set; } = [];
	public IReadOnlyList<StudentHodDashboardRegisterDto> Registers { get; set; } = [];
	public IReadOnlyList<StudentHodDashboardTeacherDto> ReportingTeachers { get; set; } = [];
	public IReadOnlyList<StudentHodDashboardAttendancePointDto> AttendanceTrend { get; set; } = [];
}

public record StudentHodDashboardPathDto(Guid StandardId, string StandardName, Guid DivisionId, string DivisionName,
	Guid SubjectId, string SubjectName, Guid MediumId, string MediumName, string BoardName);

public sealed record StudentHodDashboardRowDto(Guid StandardId, string StandardName, Guid DivisionId, string DivisionName,
	Guid SubjectId, string SubjectName, Guid MediumId, string MediumName, string BoardName,
	int? CompletedChapters, int? TotalChapters, int? PendingEvaluations, int? BehindChapters,
	IReadOnlyList<StudentHodDashboardTaskDto>? PendingTasks)
	: StudentHodDashboardPathDto(StandardId, StandardName, DivisionId, DivisionName, SubjectId, SubjectName, MediumId, MediumName, BoardName)
{
	public IReadOnlyList<StudentHodDashboardTeacherDto> Teachers { get; init; } = [];
	public IReadOnlyList<StudentHodDashboardChapterDto>? BehindChapterItems { get; init; }
}

public sealed record StudentHodDashboardTeacherDto(Guid Id, string Name);

public sealed record StudentHodDashboardChapterDto(Guid Id, string Title, DateTimeOffset? DueDate);

public sealed record StudentHodDashboardAttendancePointDto(DateOnly Date, int? ExpectedRegisters, int? SubmittedRegisters);

public sealed record StudentHodDashboardTaskDto(Guid Id, string Title, string Kind, int PendingCount);

public sealed record StudentHodDashboardRegisterDto(Guid StandardId, Guid DivisionId, string Status, bool Provisional, string? Href);
