using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.Dashboard;

public interface IStudentAdminDashboardAttendanceAnalyticsService : IApplicationService
{
	Task<StudentAdminDashboardAttendanceAnalyticsDto> ReadAsync(Guid academicYearId, Guid? boardId, Guid? mediumId,
		Guid? standardId, Guid? divisionId, DateOnly? from, DateOnly? to, string groupBy);
	Task<StudentAdminDashboardAttendanceAnalyticsDto> ReadStaffAsync(Guid academicYearId, Guid? boardId, Guid? mediumId,
		Guid? standardId, Guid? divisionId, DateOnly? from, DateOnly? to, string groupBy);
	Task<StudentPrincipalDashboardAttendanceInsightsDto> ReadPrincipalInsightsAsync(Guid academicYearId, Guid? boardId, Guid? mediumId,
		Guid? standardId, Guid? divisionId, DateOnly? from, DateOnly? schoolDate);
}

public sealed class StudentAdminDashboardAttendanceAnalyticsDto
{
	public DateOnly? From { get; set; }
	public DateOnly? To { get; set; }
	public DateTime GeneratedAt { get; set; }
	public string TimeZone { get; set; } = "";
	public List<StudentAdminDashboardAttendancePointDto> Points { get; set; } = [];
	public List<StudentAdminDashboardAttendanceClassDto> Classes { get; set; } = [];
	public string ReportHref { get; set; } = "";
}

public sealed record StudentAdminDashboardAttendancePointDto(DateOnly From, DateOnly To, int ExpectedRegisters,
	int SubmittedRegisters, double? RegisterCompletion, double? AttendanceRate, bool CoverageComplete);

public sealed record StudentAdminDashboardAttendanceClassDto(Guid StandardId, string ClassName, int ExpectedRegisters,
	int SubmittedRegisters, double? Coverage, double? AttendanceRate, string Href)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? DivisionId { get; init; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DivisionName { get; init; }
}

public sealed class StudentPrincipalDashboardAttendanceInsightsDto
{
	public DateOnly SchoolDate { get; set; }
	public DateTime GeneratedAt { get; set; }
	public string TimeZone { get; set; } = "";
	public DateOnly? From { get; set; }
	public DateOnly? To { get; set; }
	public string ReportHref { get; set; } = "";
	public List<StudentAdminDashboardAttendanceClassDto> LowAttendanceClasses { get; set; } = [];
	public List<StudentPrincipalDashboardRepeatedAbsenceDto> RepeatedAbsences { get; set; } = [];
	public int LowAttendanceClassCount => LowAttendanceClasses.Count;
	public int RepeatedAbsenceStudentCount => RepeatedAbsences.Count;
	public bool RepeatedAbsenceDetailsVisible { get; set; }
}

public sealed record StudentPrincipalDashboardRepeatedAbsenceDto(Guid StudentId, Guid EnrollmentId, string StudentName,
	Guid StandardId, Guid DivisionId, string ClassName, string DivisionName, int ConsecutiveDays,
	DateOnly From, DateOnly To, string Href);
