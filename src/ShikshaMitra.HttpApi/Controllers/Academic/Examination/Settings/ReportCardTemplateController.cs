using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Examination.Settings;
using Volo.Abp;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics.Examination_SettingsReportCardTemplates;

namespace ShikshaMitra.Controllers.Academic.Examination.Settings;

[RemoteService(Name = "ShikshaMitra"), ApiController]
[Route("api/academics/report-card-templates/{standardId:guid}")]
[Authorize(Permission.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ReportCardTemplateController(IReportCardTemplateAppService service) : ShikshaMitraController
{
	[HttpGet]
	public Task<ReportCardTemplateDto> GetAsync(Guid standardId) => service.GetAsync(standardId);

	[HttpPut("draft")]
	[Authorize(Permission.Manage)]
	public Task<ReportCardTemplateDto> SaveDraftAsync(Guid standardId, [FromBody] SaveReportCardTemplateDraftInput input) =>
		service.SaveDraftAsync(standardId, input);

	[HttpPost("activate")]
	[Authorize(Permission.Manage)]
	public Task<ReportCardTemplateDto> ActivateAsync(Guid standardId, [FromBody] ActivateReportCardTemplateInput input) =>
		service.ActivateAsync(standardId, input);
}
