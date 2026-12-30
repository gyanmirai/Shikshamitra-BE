using System;
using System.Collections.Generic;

namespace ShikshaMitra.Students.Dashboard;

public sealed class StudentStaffDashboardDto
{
	public DateTime GeneratedAt { get; init; }
	public StudentModuleDashboardFiltersDto Options { get; init; } = new();
	public List<StudentStaffDashboardRowDto> Rows { get; init; } = [];
	public List<StudentStaffDashboardClassDto> Classes { get; set; } = [];
	public StudentStaffDashboardAttendanceDto? Attendance { get; set; }
	public int? ActiveStudents { get; set; }
	public string? DirectoryHref { get; set; }
	public int? PendingLeave { get; set; }
	public string? LeaveHref { get; set; }
	public StudentModuleDashboardSectionDto? Admissions { get; set; }
	public StudentStaffLeaveAnalyticsDto? LeaveAnalytics { get; set; }
}

public sealed record StudentStaffLeaveAnalyticsDto(DateOnly From, DateOnly To, long Pending, long Approved, long Rejected, string Href);
public sealed record StudentStaffDashboardClassDto(Guid StandardId, string ClassName, int Divisions, int Students, string Href);

public sealed record StudentStaffDashboardRowDto(
	Guid BoardId, Guid MediumId, Guid StandardId, Guid DivisionId, string ClassName, string DivisionName)
{
	public int? StudentCount { get; set; }
	public string? RegisterStatus { get; set; }
	public string? RegisterHref { get; set; }
}

public sealed class StudentStaffDashboardAttendanceDto
{
	public DateOnly SchoolDate { get; init; }
	public DateOnly SchoolToday { get; init; }
	public string Availability { get; set; } = "noExpected";
	public int Submitted { get; set; }
	public int Draft { get; set; }
	public int Missing { get; set; }
	public int Expected => Submitted + Draft + Missing;
}
