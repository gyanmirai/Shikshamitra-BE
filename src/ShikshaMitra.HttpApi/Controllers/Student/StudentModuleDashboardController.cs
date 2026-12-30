using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Dashboard;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Student;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/students/dashboard")]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Dashboard.View)]
public class StudentModuleDashboardController(IStudentModuleDashboardAppService service) : AbpControllerBase
{
	[HttpGet("context")]
	public Task<StudentModuleDashboardContextDto> GetContextAsync() => service.GetContextAsync();

	[HttpGet("staff")]
	public Task<StudentStaffDashboardDto> GetStaffAsync([FromQuery] Guid academicYearId, [FromQuery] Guid? boardId = null,
		[FromQuery] Guid? mediumId = null, [FromQuery] Guid? standardId = null, [FromQuery] Guid? divisionId = null,
		[FromQuery] DateOnly? date = null, [FromQuery] bool includeAdmissions = false,
		[FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null) =>
		service.GetStaffAsync(academicYearId, boardId, mediumId, standardId, divisionId, date, includeAdmissions, from, to);

	[HttpGet("staff/filters")]
	public Task<StudentModuleDashboardFiltersDto> GetStaffFiltersAsync([FromQuery] Guid academicYearId) => service.GetStaffFiltersAsync(academicYearId);

	[HttpGet("staff/attendance-registers")]
	public Task<PagedResultDto<StudentModuleDashboardRegisterDto>> GetStaffAttendanceRegistersAsync([FromQuery] Guid academicYearId,
		[FromQuery] Guid? boardId = null, [FromQuery] Guid? mediumId = null, [FromQuery] Guid? standardId = null,
		[FromQuery] Guid? divisionId = null, [FromQuery] int skipCount = 0, [FromQuery] int maxResultCount = 20,
		[FromQuery] string? status = null, [FromQuery] DateOnly? date = null) =>
		service.GetStaffAttendanceRegistersAsync(academicYearId, boardId, mediumId, standardId, divisionId, skipCount, maxResultCount, status, date);

	[HttpGet("hod")]
	public Task<StudentHodDashboardDto> GetHodAsync([FromQuery] Guid academicYearId, [FromQuery] Guid? subjectId = null,
		[FromQuery] Guid? standardId = null, [FromQuery] Guid? divisionId = null, [FromQuery] DateOnly? date = null,
		[FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null) =>
		service.GetHodAsync(academicYearId, subjectId, standardId, divisionId, date, from, to);

	[HttpGet("teacher")]
	public Task<StudentTeacherDashboardDto> GetTeacherAsync([FromQuery] Guid academicYearId, [FromQuery] Guid? divisionId = null,
		[FromQuery] DateOnly? date = null) =>
		service.GetTeacherAsync(academicYearId, divisionId, date);

	[HttpGet("teacher/trend")]
	public Task<StudentTeacherDashboardTrendDto> GetTeacherTrendAsync([FromQuery] Guid academicYearId, [FromQuery] Guid? divisionId = null,
		[FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null) =>
		service.GetTeacherTrendAsync(academicYearId, divisionId, from, to);

	[HttpGet("teacher/follow-ups")]
	public Task<StudentTeacherDashboardFollowUpsDto> GetTeacherFollowUpsAsync([FromQuery] Guid academicYearId, [FromQuery] Guid? divisionId = null,
		[FromQuery] DateOnly? schoolDate = null, [FromQuery] DateOnly? from = null) =>
		service.GetTeacherFollowUpsAsync(academicYearId, divisionId, schoolDate, from);

	[HttpGet("sections/{section}")]
	public Task<StudentModuleDashboardSectionDto> GetSectionAsync(string section, [FromQuery] Guid academicYearId,
		[FromQuery] Guid? boardId = null, [FromQuery] Guid? mediumId = null, [FromQuery] Guid? standardId = null,
		[FromQuery] Guid? divisionId = null, [FromQuery] DateOnly? date = null, [FromQuery] bool summaryOnly = false) =>
		service.GetSectionAsync(section, academicYearId, boardId, mediumId, standardId, divisionId, date, summaryOnly);

	[HttpGet("filters")]
	public Task<StudentModuleDashboardFiltersDto> GetFiltersAsync([FromQuery] Guid academicYearId) => service.GetFiltersAsync(academicYearId);

	[HttpGet("attendance-registers")]
	public Task<PagedResultDto<StudentModuleDashboardRegisterDto>> GetAttendanceRegistersAsync(
		[FromQuery] Guid academicYearId, [FromQuery] Guid? boardId = null, [FromQuery] Guid? mediumId = null,
		[FromQuery] Guid? standardId = null, [FromQuery] Guid? divisionId = null, [FromQuery] int skipCount = 0,
		[FromQuery] int maxResultCount = 20, [FromQuery] string? status = null, [FromQuery] DateOnly? date = null) =>
		service.GetAttendanceRegistersAsync(academicYearId, boardId, mediumId, standardId, divisionId, skipCount, maxResultCount, status, date);

	[HttpGet("class-strength")]
	public Task<PagedResultDto<StudentModuleDashboardClassStrengthDto>> GetClassStrengthAsync(
		[FromQuery] Guid academicYearId, [FromQuery] Guid? boardId = null, [FromQuery] Guid? mediumId = null,
		[FromQuery] Guid? standardId = null, [FromQuery] Guid? divisionId = null, [FromQuery] int skipCount = 0,
		[FromQuery] int maxResultCount = 4) =>
		service.GetClassStrengthAsync(academicYearId, boardId, mediumId, standardId, divisionId, skipCount, maxResultCount);
}
