using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
namespace ShikshaMitra.Students.StudentEnrollments.Admissions;
public interface IAdmissionFormAppService : IApplicationService
{
	Task<PagedResultDto<AdmissionFormDto>> GetListAsync(AdmissionFormListInput input);
	Task<AdmissionFormNameAvailabilityDto> CheckNameAvailabilityAsync(string name, Guid? excludingFormId = null);
	Task<AdmissionFormDto> GetAsync(Guid id);
	Task<AdmissionFormDto> PreviewAsync(Guid id);
	Task<PagedResultDto<AdmissionFormInheritanceSourceSummaryDto>> GetInheritanceSourcesAsync(Guid id, PagedResultRequestDto input);
	Task<AdmissionFormInheritancePreviewDto> PreviewInheritanceAsync(AdmissionFormInheritancePreviewInput input);
	Task<AdmissionFormInheritancePreviewDto> GetSavedInheritancePreviewAsync(Guid id, Guid inquiryFormDefinitionId);
	Task<AdmissionFormDto> CreateAsync(CreateUpdateAdmissionFormDto input);
	Task<AdmissionFormDto> UpdateAsync(Guid id, CreateUpdateAdmissionFormDto input);
	Task<AdmissionFormDto> CloneAsync(Guid id, CloneAdmissionFormDto input);
	Task<AdmissionFormDto> CreateNewVersionAsync(Guid id);
	Task DeleteAsync(Guid id, string? concurrencyStamp = null);
	Task<AdmissionFormDto> ArchiveAsync(Guid id, string? concurrencyStamp = null);
	Task<AdmissionFormDto> RestoreAsync(Guid id, string? concurrencyStamp = null);
	Task<AdmissionFormArchiveImpactDto> GetArchiveImpactAsync(Guid id);
	Task<AdmissionFormValidationResultDto> ValidateAsync(Guid id);
	Task<AdmissionPublicationImpactDto> GetPublicationImpactAsync(Guid id);
	Task<AdmissionFormDto> ApplyVersionAsync(Guid id, ApplyAdmissionVersionDto input);
	Task<AdmissionFormDto> PublishAsync(Guid id, string? concurrencyStamp = null);
	Task<IReadOnlyList<AdmissionFormAuditEntryDto>> GetAuditAsync(Guid id);
	Task<IReadOnlyList<AdmissionFormVersionSummaryDto>> GetVersionsAsync(Guid id);
	Task<AdmissionFormVersionComparisonDto> CompareVersionsAsync(Guid id, Guid otherId);
	Task<AdmissionFormUsageDto> GetUsageAsync(Guid id);
	Task<IReadOnlyList<AdmissionFormFieldMetadataDto>> GetFieldTypesAsync();
	Task<IReadOnlyList<AdmissionFormSystemFieldMetadataDto>> GetSystemFieldsAsync();
	Task<IReadOnlyList<AdmissionFormDataSourceMetadataDto>> GetDataSourcesAsync();
	Task<IReadOnlyList<AdmissionFormOptionDto>> GetOptionsAsync(string sourceKey, Guid? parentId = null, Guid? academicYearId = null,
		string? searchTerm = null, int skipCount = 0, int maxResultCount = 20, List<Guid>? selectedIds = null);
}
