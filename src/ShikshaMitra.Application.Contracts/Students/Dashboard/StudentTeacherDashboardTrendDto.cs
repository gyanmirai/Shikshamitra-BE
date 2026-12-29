using System;
using System.Collections.Generic;

namespace ShikshaMitra.Students.Dashboard;

public class StudentTeacherDashboardTrendDto
{
	public DateOnly? From { get; set; }
	public DateOnly? To { get; set; }
	public int BelowTargetCount { get; set; }
	public decimal Threshold { get; set; }
	public List<StudentTeacherDashboardTrendPointDto> Points { get; set; } = [];
	public string? ReportHref { get; set; }
	public string? BelowTargetHref { get; set; }
	public string? BelowTargetReportHref { get; set; }
	public int? ExpectedRegisters { get; set; }
	public int? SubmittedRegisters { get; set; }
	public int? Present { get; set; }
	public int? Absent { get; set; }
	public int? ApprovedLeave { get; set; }
	public List<StudentTeacherDashboardAnalyticsClassDto> Classes { get; set; } = [];
	public bool BelowTargetDetailsVisible { get; set; }
	public List<StudentTeacherDashboardBelowTargetDto> BelowTargetStudents { get; set; } = [];
}

public sealed record StudentTeacherDashboardTrendPointDto(DateOnly Date, double? Percentage)
{
	public int? ExpectedRegisters { get; set; }
	public int? SubmittedRegisters { get; set; }
}

public sealed class StudentTeacherDashboardAnalyticsClassDto : StudentTeacherDashboardClassDto
{
	public int? ActiveStudents { get; set; }
	public int? ExpectedRegisters { get; set; }
	public int? SubmittedRegisters { get; set; }
	public double? AttendanceRate { get; set; }
	public string ReportHref { get; set; } = "";
}

public sealed record StudentTeacherDashboardBelowTargetDto(Guid StudentId, Guid EnrollmentId, string Name,
	string ClassName, string DivisionName, double Percentage, int ExpectedDays, int RecordedDays, bool IsProvisional, string Href,
	DateOnly? LastAbsentDate);
