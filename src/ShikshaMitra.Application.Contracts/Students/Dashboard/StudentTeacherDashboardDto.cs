using System;
using System.Collections.Generic;

namespace ShikshaMitra.Students.Dashboard;

public class StudentTeacherDashboardDto
{
	public DateOnly SchoolDate { get; set; }
	public DateOnly SchoolToday { get; set; }
	public string Availability { get; set; } = "available";
	public bool Provisional { get; set; }
	public bool CanViewBirthdays { get; set; }
	public bool CanViewTrend { get; set; }
	public List<StudentTeacherDashboardClassDto> Classes { get; set; } = [];
	public int? ActiveStudents { get; set; }
	public List<StudentTeacherDashboardRegisterDto>? Registers { get; set; }
	public int? AbsentCount { get; set; }
	public List<StudentTeacherDashboardAbsenceDto>? Absences { get; set; }
	public long? PendingLeaveCount { get; set; }
	public string? StudentsHref { get; set; }
	public string? PendingLeaveHref { get; set; }
}

public class StudentTeacherDashboardClassDto
{
	public Guid BoardId { get; set; }
	public Guid MediumId { get; set; }
	public Guid StandardId { get; set; }
	public Guid DivisionId { get; set; }
	public string BoardName { get; set; } = "";
	public string MediumName { get; set; } = "";
	public string ClassName { get; set; } = "";
	public string DivisionName { get; set; } = "";
	public string? StudentsHref { get; set; }
	public string? PendingLeaveHref { get; set; }
}

public sealed class StudentTeacherDashboardRegisterDto : StudentTeacherDashboardClassDto
{
	public string Status { get; set; } = "notScheduled";
	public int? Present { get; set; }
	public int? Absent { get; set; }
	public int? OnApprovedLeave { get; set; }
	public string? Href { get; set; }
	public bool CanMark { get; set; }
}

public sealed record StudentTeacherDashboardAbsenceDto(Guid StudentId, string Name, string ClassName, string DivisionName, string Href);
