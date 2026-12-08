using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp.AspNetCore.Mvc;
using CertificatePermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.Records_Certificates;
using TemplatePermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.Records_CertificateTemplates;

namespace ShikshaMitra.HttpApi.Controllers.Students.Records;

[ApiController]
[Authorize]
[Route("api/students/records/certificates/design-templates")]
public class StudentCertificateDesignTemplateController(IStudentCertificateDesignTemplateAppService templates) : AbpController
{
	[HttpGet]
	[Authorize(TemplatePermissions.View)]
	public async Task<Result<List<StudentCertificateDesignTemplateSummaryDto>>> GetList([FromQuery] StudentCertificateType certificateType) =>
		Result.Success(await templates.GetListAsync(certificateType));

	[HttpGet("options")]
	[Authorize(CertificatePermissions.View)]
	public async Task<Result<List<StudentCertificateDesignOptionDto>>> GetOptions([FromQuery] StudentCertificateType certificateType) =>
		Result.Success(await templates.GetOptionsAsync(certificateType));

	[HttpGet("starter")]
	[Authorize(TemplatePermissions.View)]
	public async Task<Result<StudentCertificateDesignDto>> GetStarter([FromQuery] StudentCertificateType certificateType) =>
		Result.Success(await templates.GetStarterAsync(certificateType));

	[HttpGet("placeholders")]
	[Authorize(TemplatePermissions.View)]
	public async Task<Result<string[]>> GetPlaceholders([FromQuery] StudentCertificateType certificateType) =>
		Result.Success(await templates.GetPlaceholdersAsync(certificateType));

	[HttpGet("{id:guid}")]
	[Authorize(TemplatePermissions.View)]
	public async Task<Result<StudentCertificateDesignTemplateDto>> Get(Guid id) =>
		Result.Success(await templates.GetAsync(id));

	[HttpGet("{id:guid}/versions/{revisionId:guid}")]
	[Authorize(TemplatePermissions.View)]
	public async Task<Result<StudentCertificateDesignRevisionDto>> GetVersion(Guid id, Guid revisionId) =>
		Result.Success(await templates.GetVersionAsync(id, revisionId));

	[HttpPost("preview")]
	[Authorize(TemplatePermissions.View)]
	public async Task<Result<StudentCertificateDesignPreviewResultDto>> Preview([FromBody] StudentCertificateDesignPreviewDto input) =>
		Result.Success(await templates.PreviewAsync(input));

	[HttpPost]
	[Authorize(TemplatePermissions.View)]
	[Authorize(TemplatePermissions.Add)]
	public async Task<Result<StudentCertificateDesignTemplateDto>> SaveDraft([FromBody] SaveStudentCertificateDesignTemplateDto input) =>
		Result.Success(await templates.SaveDraftAsync(input));

	[HttpPost("{id:guid}/publish")]
	[Authorize(TemplatePermissions.View)]
	[Authorize(TemplatePermissions.Add)]
	public async Task<Result<StudentCertificateDesignTemplateDto>> Publish(Guid id, [FromBody] StudentCertificateDesignTemplateActionDto input) =>
		Result.Success(await templates.PublishAsync(id, input));

	[HttpPost("{id:guid}/default")]
	[Authorize(TemplatePermissions.View)]
	[Authorize(TemplatePermissions.Add)]
	public async Task<Result<StudentCertificateDesignTemplateDto>> SetDefault(Guid id, [FromBody] StudentCertificateDesignTemplateActionDto input) =>
		Result.Success(await templates.SetDefaultAsync(id, input));

	[HttpPost("{id:guid}/archive")]
	[Authorize(TemplatePermissions.View)]
	[Authorize(TemplatePermissions.Add)]
	public async Task<Result<StudentCertificateDesignTemplateDto>> Archive(Guid id, [FromBody] StudentCertificateDesignTemplateActionDto input) =>
		Result.Success(await templates.ArchiveAsync(id, input));
}
