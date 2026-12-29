using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.Dashboard;

public interface IStudentAdminDashboardTasksAppService : IApplicationService
{
	Task<StudentAdminDashboardTasksDto> GetAsync(StudentAdminDashboardTasksInput input);
	Task<StudentAdminDashboardTaskPageDto> GetQueueAsync(string queue, StudentAdminDashboardTaskPageInput input);
	Task<StudentAdminDashboardTasksDto> GetStaffAsync(StudentAdminDashboardTasksInput input);
	Task<StudentAdminDashboardTaskPageDto> GetStaffQueueAsync(string queue, StudentAdminDashboardTaskPageInput input);
}

public class StudentAdminDashboardTasksInput
{
	[Required] public Guid AcademicYearId { get; set; }
	public Guid? BoardId { get; set; }
	public Guid? MediumId { get; set; }
	public Guid? StandardId { get; set; }
	public Guid? DivisionId { get; set; }
	public DateOnly? Date { get; set; }
}

public class StudentAdminDashboardTaskPageInput : StudentAdminDashboardTasksInput
{
	[Range(0, int.MaxValue)] public int SkipCount { get; set; }
	[Range(1, 100)] public int MaxResultCount { get; set; } = 20;
	[StringLength(150)] public string? Search { get; set; }
}

public sealed record StudentAdminDashboardTaskQueueDto(
	string Id, string Module, string Priority, string Label, long Count, string Href);

public sealed record StudentAdminDashboardTasksDto(
	DateTime GeneratedAt, DateOnly SchoolDate, IReadOnlyList<StudentAdminDashboardTaskQueueDto> Queues);

public sealed record StudentAdminDashboardTaskRowDto(
	Guid Id, string Name, string? Reference, string? ClassName, string? DivisionName,
	string Work, string Status, string? Owner, DateTime? DueAt, string? Href);

public sealed record StudentAdminDashboardTaskPageDto(
	long TotalCount, IReadOnlyList<StudentAdminDashboardTaskRowDto> Items, StudentAdminDashboardTaskQueueDto Queue);
