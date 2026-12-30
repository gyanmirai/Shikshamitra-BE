using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.Dashboard;

public sealed class StudentAdminDashboardActivityInput : PagedResultRequestDto
{
	public Guid AcademicYearId { get; set; }
	public Guid? BoardId { get; set; }
	public Guid? MediumId { get; set; }
	public Guid? StandardId { get; set; }
	public Guid? DivisionId { get; set; }
	public DateOnly? From { get; set; }
	public DateOnly? To { get; set; }
	[MaxLength(10)] public string? GroupBy { get; set; }
	[MaxLength(16)] public string? Module { get; set; }
	public bool? IncludeWorkflows { get; set; }
	public bool IncludeConversion { get; set; } = true;
	[MaxLength(128)] public string? Search { get; set; }
}

public interface IStudentAdminDashboardActivityAppService : IApplicationService
{
	Task<StudentAdminDashboardActivityDto> GetAsync(StudentAdminDashboardActivityInput input);
	Task<PagedResultDto<StudentAdminDashboardActivityRowDto>> GetMetricAsync(string metric, StudentAdminDashboardActivityInput input);
	Task<StudentAdminDashboardActivityDto> GetStaffAsync(StudentAdminDashboardActivityInput input);
	Task<PagedResultDto<StudentAdminDashboardActivityRowDto>> GetStaffMetricAsync(string metric, StudentAdminDashboardActivityInput input);
	Task<StudentPrincipalEnrollmentGrowthDto> GetPrincipalEnrollmentGrowthAsync(StudentAdminDashboardActivityInput input);
}

public sealed class StudentAdminDashboardActivityDto
{
	public DateTime GeneratedAt { get; set; }
	public DateOnly From { get; set; }
	public DateOnly To { get; set; }
	public string GroupBy { get; set; } = "day";
	public List<StudentAdminDashboardActivityMetricDto> Milestones { get; set; } = [];
	public List<StudentAdminDashboardActivityBucketDto> Buckets { get; set; } = [];
	public StudentAdminDashboardConversionDto? Conversion { get; set; }
	public List<StudentAdminDashboardActivityRowDto> Recent { get; set; } = [];
	public List<StudentAdminDashboardActivityWorkflowDto> Workflows { get; set; } = [];
}

public sealed record StudentAdminDashboardActivityMetricDto(string Id, string Label, int Value, string? Href = null);
public sealed record StudentAdminDashboardActivityBucketDto(DateOnly From, DateOnly To, List<StudentAdminDashboardActivityMetricDto> Values);
public sealed record StudentAdminDashboardConversionDto(int Inquiries, int Submitted, int Finalized, decimal? Rate, DateTime AsOf);
public sealed record StudentAdminDashboardActivityRowDto(Guid Id, string Metric, string Name, string Reference,
	string? ClassName, string? DivisionName, DateTime OccurredAt, string Href);
public sealed record StudentAdminDashboardActivityWorkflowDto(Guid Id, string Name, int Version,
	List<StudentAdminDashboardActivityStageDto> Stages);
public sealed record StudentAdminDashboardActivityStageDto(string Id, string Label, int Value, decimal? AverageDays, string Href);

public sealed class StudentPrincipalEnrollmentGrowthDto
{
	public DateOnly From { get; set; }
	public DateOnly To { get; set; }
	public string GroupBy { get; set; } = "day";
	public DateTime GeneratedAt { get; set; }
	public List<StudentPrincipalEnrollmentGrowthPointDto> Points { get; set; } = [];
	public int VerifiedEnrollmentCount { get; set; }
	public int UnknownEnrollmentDates { get; set; }
	public int CurrentActiveStudents { get; set; }
	public int? NetGrowth { get; set; }
	public bool HeadcountHistoryComplete { get; set; }
	public string Href { get; set; } = "";
}

public sealed record StudentPrincipalEnrollmentGrowthPointDto(DateOnly From, DateOnly To, int NewEnrollments, int? ActiveStudents);
