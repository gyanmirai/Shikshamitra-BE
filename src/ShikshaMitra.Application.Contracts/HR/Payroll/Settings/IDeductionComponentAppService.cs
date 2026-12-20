using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.Settings;

public interface IDeductionComponentAppService : ICrudAppService<
	DeductionComponentDto,
	Guid,
	PagedAndSortedResultRequestDto,
	CreateDeductionComponentDto,
	UpdateDeductionComponentDto>
{
	Task<PagedResultDto<DeductionComponentDto>> GetFilteredListAsync(int skipCount, int maxResultCount, string? search);

	Task<PagedResultDto<DeductionComponentDto>> GetAllActiveAsync(PagedResultRequestDto input);

	Task<PayrollComponentUpdateImpactPreviewDto> PreviewUpdateImpactAsync(
		Guid id,
		UpdateDeductionComponentDto input,
		bool includeEmployees = false,
		int skipCount = 0,
		int maxResultCount = 20);

	Task<PayrollComponentUpdateImpactPreviewDto> PreviewDeleteImpactAsync(
		Guid id,
		bool includeEmployees = false,
		int skipCount = 0,
		int maxResultCount = 20);

	Task DeleteConfirmedAsync(Guid id, string previewHash);

	Task ActivateAsync(Guid id);

	Task DeactivateAsync(Guid id);
}
