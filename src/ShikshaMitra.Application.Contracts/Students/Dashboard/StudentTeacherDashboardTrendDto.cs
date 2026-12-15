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
}

public sealed record StudentTeacherDashboardTrendPointDto(DateOnly Date, double? Percentage);
