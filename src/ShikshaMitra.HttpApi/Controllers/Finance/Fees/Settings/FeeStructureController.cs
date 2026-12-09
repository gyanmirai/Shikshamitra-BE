
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.HttpApi.Controllers.Finance.Fees.Settings;

[RemoteService]
[Area("finance")]
[Route("api/fee-structures")]
[Authorize]
public class FeeStructureController(
	IFeeStructureAppService feeStructureAppService
) : AbpController
{
 [HttpGet("summaries")]
 [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
 public Task<List<FeeStructureSummaryDto>> GetSummariesAsync([FromQuery] Guid standardId) => feeStructureAppService.GetSummariesAsync(standardId);

 [HttpPut("class/{standardId:guid}/default")]
 [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
 public Task SetClassDefaultAsync(Guid standardId, [FromBody] FeeStructureClassDefaultRequest input) =>
  feeStructureAppService.SetClassDefaultAsync(standardId, input);

 [HttpGet("{id:guid}")]
 [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
 public Task<FeeStructureCreateResponse> GetDetailAsync(Guid id) => feeStructureAppService.GetDetailAsync(id);

 [HttpGet("catalogue")]
 [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
 public Task<FeeStructureCatalogueDto> GetCatalogueAsync([FromQuery] Guid feeStructureMetadataId, [FromQuery] Guid standardId) => feeStructureAppService.GetCatalogueAsync(feeStructureMetadataId, standardId);

 [HttpGet("term-schedule")]
 [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
 [Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_PaymentTerms.View)]
 public Task<FeeStructureTermOptionDto> GetTermScheduleAsync([FromQuery] Guid feeStructureMetadataId, [FromQuery] Guid standardId, [FromQuery] Guid paymentTermId, [FromQuery] Guid versionId) => feeStructureAppService.GetTermScheduleAsync(feeStructureMetadataId, standardId, paymentTermId, versionId);

    [HttpPost]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public Task<FeeStructureCreateResponse> CreateAsync(
        [FromQuery] Guid feeStructureMetadataId,
        [FromBody] StandardFeeStructureSaveRequest input)
    {
        return feeStructureAppService.CreateAsync(feeStructureMetadataId, input);
    }

    [HttpPut("{id}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
    public Task<FeeStructureCreateResponse> UpdateAsync(Guid id, [FromBody] StandardFeeStructureRequest input)
    {
        return feeStructureAppService.UpdateAsync(id, input);
    }

    [HttpDelete("{id}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Delete)]
	public Task DeleteAsync(Guid id)
    {
        return feeStructureAppService.DeleteAsync(id);
    }

    [HttpGet]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
    public Task<StandardFeeStructureResponse> GetByStandardAsync([FromQuery] Guid standardId)
    {
        return feeStructureAppService.GetByStandardAsync(standardId);
    }

    [HttpPatch("{id}/lock")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public Task LockAsync(Guid id)
    {
        return feeStructureAppService.LockAsync(id);
    }

    [HttpGet("academic-year-months")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
    public Task<List<AcademicYearMonthItem>> GetMonthsByAcademicYearAsync([FromQuery] Guid academicYearId)
    {
        return feeStructureAppService.GetMonthsByAcademicYearAsync(academicYearId);
    }

	[HttpPost("collection-policy-impact")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add)]
	public Task<CollectionPolicyAttachmentImpactResponse> ValidateCollectionPolicyAttachmentAsync(
		[FromBody] CollectionPolicyAttachmentImpactRequest input)
	{
		return feeStructureAppService.ValidateCollectionPolicyAttachmentAsync(input);
	}

	[HttpGet("context")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
	public Task<FeeStructureContextDto> GetContextAsync([FromQuery] Guid feeStructureMetadataId, [FromQuery] Guid standardId) =>
		feeStructureAppService.GetContextAsync(feeStructureMetadataId, standardId);

	[HttpGet("{id}/copy-policies")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
	public Task<List<FeeStructureCopyPolicyDto>> GetCopyPoliciesAsync(Guid id, [FromQuery] Guid feeStructureMetadataId, [FromQuery] Guid standardId) =>
		feeStructureAppService.GetCopyPoliciesAsync(id, feeStructureMetadataId, standardId);

	[HttpPatch("{id}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public Task<FeeStructureCreateResponse> PatchAsync(Guid id, [FromBody] FeeStructurePatchRequest input) => feeStructureAppService.PatchAsync(id, input);

	[HttpGet("settings")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
	public Task<FeeStructureSettingsDto> GetSettingsAsync([FromQuery] Guid feeStructureMetadataId, [FromQuery] Guid standardId) =>
		feeStructureAppService.GetSettingsAsync(feeStructureMetadataId, standardId);

	[HttpPost("preview")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
	public Task<FeeStructurePreviewDto> PreviewAsync([FromBody] FeeStructurePreviewRequest input) => feeStructureAppService.PreviewAsync(input);

	[HttpPost("{id}/publish")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public Task<FeeStructureCreateResponse> PublishAsync(Guid id, [FromBody] FeeStructurePublishRequest input) => feeStructureAppService.PublishAsync(id, input);

	[HttpPost("{id}/revisions")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public Task<FeeStructureCreateResponse> CreateRevisionAsync(Guid id, [FromBody] FeeStructureRevisionRequest input) => feeStructureAppService.CreateRevisionAsync(id, input);
}
