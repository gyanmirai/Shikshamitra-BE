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
[Route("api/students/dashboard/admin/activity")]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Dashboard.View)]
[Authorize(ShikshaMitraModulePermissions.Students)]
[Authorize(ShikshaMitraSubModulePermissions.StudentDashboard)]
public class StudentAdminDashboardActivityController(IStudentAdminDashboardActivityAppService service) : AbpControllerBase
{
	[HttpGet]
	public Task<StudentAdminDashboardActivityDto> GetAsync([FromQuery] StudentAdminDashboardActivityInput input) =>
		service.GetAsync(input);

	[HttpGet("{metric}")]
	public Task<PagedResultDto<StudentAdminDashboardActivityRowDto>> GetMetricAsync(string metric, [FromQuery] StudentAdminDashboardActivityInput input) =>
		service.GetMetricAsync(metric, input);

	[HttpGet("/api/students/dashboard/staff/activity")]
	public Task<StudentAdminDashboardActivityDto> GetStaffAsync([FromQuery] StudentAdminDashboardActivityInput input) => service.GetStaffAsync(input);

	[HttpGet("/api/students/dashboard/staff/activity/{metric}")]
	public Task<PagedResultDto<StudentAdminDashboardActivityRowDto>> GetStaffMetricAsync(string metric, [FromQuery] StudentAdminDashboardActivityInput input) => service.GetStaffMetricAsync(metric, input);
}
