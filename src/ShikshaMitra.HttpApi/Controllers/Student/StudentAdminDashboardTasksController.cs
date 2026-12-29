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
[Route("api/students/dashboard/admin/tasks")]
[Authorize(ShikshaMitraSubmodulePermissions.Students.Dashboard.View)]
[Authorize(ShikshaMitraModulePermissions.Students)]
[Authorize(ShikshaMitraSubModulePermissions.StudentDashboard)]
public class StudentAdminDashboardTasksController(IStudentAdminDashboardTasksAppService service) : AbpControllerBase
{
	[HttpGet]
	public Task<StudentAdminDashboardTasksDto> GetAsync([FromQuery] StudentAdminDashboardTasksInput input) => service.GetAsync(input);

	[HttpGet("{queue}")]
	public Task<StudentAdminDashboardTaskPageDto> GetQueueAsync(string queue, [FromQuery] StudentAdminDashboardTaskPageInput input) =>
		service.GetQueueAsync(queue, input);

	[HttpGet("/api/students/dashboard/staff/tasks")]
	public Task<StudentAdminDashboardTasksDto> GetStaffAsync([FromQuery] StudentAdminDashboardTasksInput input) => service.GetStaffAsync(input);

	[HttpGet("/api/students/dashboard/staff/tasks/{queue}")]
	public Task<StudentAdminDashboardTaskPageDto> GetStaffQueueAsync(string queue, [FromQuery] StudentAdminDashboardTaskPageInput input) => service.GetStaffQueueAsync(queue, input);
}
