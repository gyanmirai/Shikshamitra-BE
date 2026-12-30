using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Dashboard;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Academic.Dashboard;

[Area("app"), RemoteService(Name = "Default"), Route("api/academic/dashboard/insights"), Authorize]
public class AcademicInsightsController(IAcademicInsightsAppService insights) : AbpControllerBase
{
	[HttpGet]
	public Task<AcademicInsightsDto> GetAsync([FromQuery] AcademicInsightsInput input) => insights.GetAsync(input);

	[HttpGet("class-overview")]
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Dashboard.View)]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public Task<AcademicClassOverviewDto> GetClassOverviewAsync([FromQuery] AcademicInsightsInput input) =>
		insights.GetClassOverviewAsync(input);

	[HttpGet("attention")]
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Dashboard.View)]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public Task<AcademicInsightAttentionDto> GetAttentionAsync([FromQuery] AcademicInsightsInput input) =>
		insights.GetAttentionAsync(input);

	[HttpGet("teaching-week")]
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Dashboard.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public Task<AcademicTeachingWeekDto> GetTeachingWeekAsync([FromQuery] AcademicTeachingWeekInput input) =>
		insights.GetTeachingWeekAsync(input);
}
