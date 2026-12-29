using System;
using System.Collections.Generic;

namespace ShikshaMitra.Students.Dashboard;

public sealed class StudentTeacherDashboardFollowUpsDto
{
	public DateOnly SchoolDate { get; set; }
	public DateOnly? From { get; set; }
	public DateOnly? To { get; set; }
	public bool RepeatedAbsenceDetailsVisible { get; set; }
	public List<StudentPrincipalDashboardRepeatedAbsenceDto> RepeatedAbsences { get; set; } = [];
	public int RepeatedAbsenceStudentCount => RepeatedAbsences.Count;
	public string? ReportHref { get; set; }
}
