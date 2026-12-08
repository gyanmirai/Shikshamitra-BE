using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[ApiController, Authorize]
[Route("api/student/enrollment/admissions/forms")]
public class AdmissionFormsController(IAdmissionFormAppService service) : AbpController
{
	[HttpGet, Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)] public async Task<Result<PagedResultDto<AdmissionFormDto>>> GetListAsync([FromQuery] AdmissionFormListInput input) => Result.Success(await service.GetListAsync(input));
	[HttpGet("name-availability"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Manage)] public async Task<Result<AdmissionFormNameAvailabilityDto>> CheckNameAvailabilityAsync([FromQuery] string name, [FromQuery] Guid? excludingFormId = null) => Result.Success(await service.CheckNameAvailabilityAsync(name, excludingFormId));
	[HttpGet("{id:guid}"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)] public async Task<Result<AdmissionFormDto>> GetAsync(Guid id) => Result.Success(await service.GetAsync(id));
	[HttpGet("{id:guid}/preview"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)] public async Task<Result<AdmissionFormDto>> PreviewAsync(Guid id) => Result.Success(await service.PreviewAsync(id));
	[HttpGet("{id:guid}/inheritance/sources"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.ViewUsage)]
	public async Task<Result<PagedResultDto<AdmissionFormInheritanceSourceSummaryDto>>> GetInheritanceSourcesAsync(Guid id, [FromQuery] PagedResultRequestDto input) => Result.Success(await service.GetInheritanceSourcesAsync(id, input));
	[HttpPost("inheritance/preview"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Manage)]
	public async Task<Result<AdmissionFormInheritancePreviewDto>> PreviewInheritanceAsync(AdmissionFormInheritancePreviewInput input) => Result.Success(await service.PreviewInheritanceAsync(input));
	[HttpGet("{id:guid}/inheritance-preview"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public async Task<Result<AdmissionFormInheritancePreviewDto>> GetSavedInheritancePreviewAsync(Guid id, [FromQuery] Guid inquiryFormDefinitionId) => Result.Success(await service.GetSavedInheritancePreviewAsync(id, inquiryFormDefinitionId));
	[HttpGet("metadata/field-types"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)] public async Task<Result<IReadOnlyList<AdmissionFormFieldMetadataDto>>> GetFieldTypesAsync() => Result.Success(await service.GetFieldTypesAsync());
	[HttpGet("metadata/system-fields"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)] public async Task<Result<IReadOnlyList<AdmissionFormSystemFieldMetadataDto>>> GetSystemFieldsAsync() => Result.Success(await service.GetSystemFieldsAsync());
	[HttpGet("metadata/data-sources"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)] public async Task<Result<IReadOnlyList<AdmissionFormDataSourceMetadataDto>>> GetDataSourcesAsync() => Result.Success(await service.GetDataSourcesAsync());
	[HttpGet("metadata/options")]
	public async Task<Result<IReadOnlyList<AdmissionFormOptionDto>>> GetOptionsAsync([FromQuery] string sourceKey,
		[FromQuery] Guid? parentId = null, [FromQuery] Guid? academicYearId = null, [FromQuery] string? searchTerm = null,
		[FromQuery] int skipCount = 0, [FromQuery] int maxResultCount = 20, [FromQuery] List<Guid>? selectedIds = null) =>
		Result.Success(await service.GetOptionsAsync(sourceKey, parentId, academicYearId, searchTerm, skipCount, maxResultCount, selectedIds));
	[HttpPost, Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Manage)] public async Task<Result<AdmissionFormDto>> CreateAsync(CreateUpdateAdmissionFormDto input) => Result.Success(await service.CreateAsync(input));
	[HttpPut("{id:guid}"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Manage)] public async Task<Result<AdmissionFormDto>> UpdateAsync(Guid id, CreateUpdateAdmissionFormDto input) => Result.Success(await service.UpdateAsync(id, input));
	[HttpPost("{id:guid}/clone"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Manage)] public async Task<Result<AdmissionFormDto>> CloneAsync(Guid id, CloneAdmissionFormDto input) => Result.Success(await service.CloneAsync(id, input));
	[HttpPost("{id:guid}/versions"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.CreateVersion)] public async Task<Result<AdmissionFormDto>> CreateNewVersionAsync(Guid id) => Result.Success(await service.CreateNewVersionAsync(id));
	[HttpDelete("{id:guid}"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Delete)] public async Task<Result> DeleteAsync(Guid id, [FromQuery] string? concurrencyStamp = null) { await service.DeleteAsync(id, concurrencyStamp); return Result.Success(); }
	[HttpPost("{id:guid}/archive"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Archive)] public async Task<Result<AdmissionFormDto>> ArchiveAsync(Guid id, [FromQuery] string? concurrencyStamp = null) => Result.Success(await service.ArchiveAsync(id, concurrencyStamp));
	[HttpPost("{id:guid}/restore"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Archive)] public async Task<Result<AdmissionFormDto>> RestoreAsync(Guid id, [FromQuery] string? concurrencyStamp = null) => Result.Success(await service.RestoreAsync(id, concurrencyStamp));
	[HttpGet("{id:guid}/archive-impact"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Archive)] public async Task<Result<AdmissionFormArchiveImpactDto>> GetArchiveImpactAsync(Guid id) => Result.Success(await service.GetArchiveImpactAsync(id));
	[HttpPost("{id:guid}/validate"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)] public async Task<Result<AdmissionFormValidationResultDto>> ValidateAsync(Guid id) => Result.Success(await service.ValidateAsync(id));
	[HttpGet("{id:guid}/publication-impact")]
	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Publish)]
	public async Task<Result<AdmissionPublicationImpactDto>> GetPublicationImpactAsync(Guid id) =>
		Result.Success(await service.GetPublicationImpactAsync(id));
	[HttpPost("{id:guid}/apply-version")]
	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Publish)]
	public async Task<Result<AdmissionFormDto>> ApplyVersionAsync(Guid id, ApplyAdmissionVersionDto input) =>
		Result.Success(await service.ApplyVersionAsync(id, input));
	[HttpPost("{id:guid}/publish"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Publish)] public async Task<Result<AdmissionFormDto>> PublishAsync(Guid id, [FromQuery] string? concurrencyStamp = null) => Result.Success(await service.PublishAsync(id, concurrencyStamp));
	[HttpGet("{id:guid}/audit"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)] public async Task<Result<IReadOnlyList<AdmissionFormAuditEntryDto>>> GetAuditAsync(Guid id) => Result.Success(await service.GetAuditAsync(id));
	[HttpGet("{id:guid}/versions"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)] public async Task<Result<IReadOnlyList<AdmissionFormVersionSummaryDto>>> GetVersionsAsync(Guid id) => Result.Success(await service.GetVersionsAsync(id));
	[HttpGet("{id:guid}/compare/{otherId:guid}"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)] public async Task<Result<AdmissionFormVersionComparisonDto>> CompareVersionsAsync(Guid id, Guid otherId) => Result.Success(await service.CompareVersionsAsync(id, otherId));
	[HttpGet("{id:guid}/usage"), Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.ViewUsage)] public async Task<Result<AdmissionFormUsageDto>> GetUsageAsync(Guid id) => Result.Success(await service.GetUsageAsync(id));
}
