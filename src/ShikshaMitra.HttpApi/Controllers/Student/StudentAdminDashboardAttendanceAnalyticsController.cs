using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Dashboard;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Student;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/students/dashboard/admin/analytics")]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Dashboard.View)]
public class StudentAdminDashboardAttendanceAnalyticsController(IStudentAdminDashboardAttendanceAnalyticsService service) : AbpControllerBase
{
	[HttpGet("attendance")]
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_Reports.View)]
	public Task<StudentAdminDashboardAttendanceAnalyticsDto> GetAttendanceAsync([FromQuery] Guid academicYearId,
		[FromQuery] Guid? boardId = null, [FromQuery] Guid? mediumId = null, [FromQuery] Guid? standardId = null,
		[FromQuery] Guid? divisionId = null, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, [FromQuery] string groupBy = "week") =>
		service.ReadAsync(academicYearId, boardId, mediumId, standardId, divisionId, from, to, groupBy);

	[HttpGet("/api/students/dashboard/staff/analytics/attendance")]
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_Reports.View)]
	public Task<StudentAdminDashboardAttendanceAnalyticsDto> GetStaffAttendanceAsync([FromQuery] Guid academicYearId,
		[FromQuery] Guid? boardId = null, [FromQuery] Guid? mediumId = null, [FromQuery] Guid? standardId = null,
		[FromQuery] Guid? divisionId = null, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, [FromQuery] string groupBy = "week") =>
		service.ReadStaffAsync(academicYearId, boardId, mediumId, standardId, divisionId, from, to, groupBy);

	[HttpGet("/api/students/dashboard/principal/attendance-insights")]
	[Authorize(ShikshaMitraSubmodulePermissions.Students.Attendance_Reports.View)]
	public Task<StudentPrincipalDashboardAttendanceInsightsDto> GetPrincipalInsightsAsync([FromQuery] Guid academicYearId,
		[FromQuery] Guid? boardId = null, [FromQuery] Guid? mediumId = null, [FromQuery] Guid? standardId = null,
		[FromQuery] Guid? divisionId = null, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? schoolDate = null) =>
		service.ReadPrincipalInsightsAsync(academicYearId, boardId, mediumId, standardId, divisionId, from, schoolDate);
}
