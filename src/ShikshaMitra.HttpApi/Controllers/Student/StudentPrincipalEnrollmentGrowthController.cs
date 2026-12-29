using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Dashboard;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Controllers.Student;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/students/dashboard/principal/enrollment-growth")]
[Authorize(P.Dashboard.View)]
[Authorize(ShikshaMitraModulePermissions.Students)]
[Authorize(ShikshaMitraSubModulePermissions.StudentDashboard)]
[Authorize(P.Records_StudentList.View)]
[Authorize(ShikshaMitraSubModulePermissions.Records)]
public class StudentPrincipalEnrollmentGrowthController(IStudentAdminDashboardActivityAppService service) : AbpControllerBase
{
	[HttpGet]
	public Task<StudentPrincipalEnrollmentGrowthDto> GetAsync([FromQuery] StudentAdminDashboardActivityInput input) =>
		service.GetPrincipalEnrollmentGrowthAsync(input);
}
