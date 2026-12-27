using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.Settings;

[RemoteService(false)]
public class DeductionComponentAppService(
	IRepository<DeductionComponent, Guid> repository,
	Lazy<DeductionComponentMutationService> mutationService,
	DeductionComponentReader reader) : CrudAppService<
		DeductionComponent,
		DeductionComponentDto,
		Guid,
		PagedAndSortedResultRequestDto,
		CreateDeductionComponentDto,
		UpdateDeductionComponentDto>(repository), IDeductionComponentAppService
{
	public override Task<DeductionComponentDto> CreateAsync(CreateDeductionComponentDto input) =>
		mutationService.Value.CreateAsync(input);

	public override Task<DeductionComponentDto> UpdateAsync(Guid id, UpdateDeductionComponentDto input) =>
		mutationService.Value.UpdateAsync(id, input);

	public Task<PayrollComponentUpdateImpactPreviewDto> PreviewUpdateImpactAsync(
		Guid id,
		UpdateDeductionComponentDto input,
		bool includeEmployees = false,
		int skipCount = 0,
		int maxResultCount = 20) =>
		mutationService.Value.PreviewUpdateImpactAsync(id, input, includeEmployees, skipCount, maxResultCount);

	public Task<PayrollComponentUpdateImpactPreviewDto> PreviewDeleteImpactAsync(
		Guid id,
		bool includeEmployees = false,
		int skipCount = 0,
		int maxResultCount = 20) =>
		mutationService.Value.PreviewDeleteImpactAsync(id, includeEmployees, skipCount, maxResultCount);

	public override Task DeleteAsync(Guid id)
	{
		throw new BusinessException(HRErrorCodes.PayrollComponentPreviewRequired)
			.WithData("message", "Preview payroll component delete impact before deleting.");
	}

	public Task DeleteConfirmedAsync(Guid id, string previewHash) =>
		mutationService.Value.DeleteConfirmedAsync(id, previewHash);

	public override Task<PagedResultDto<DeductionComponentDto>> GetListAsync(PagedAndSortedResultRequestDto input) =>
		GetFilteredListAsync(input.SkipCount, input.MaxResultCount, null);

	public override Task<DeductionComponentDto> GetAsync(Guid id) =>
		reader.GetAsync(id);

	public Task<PagedResultDto<DeductionComponentDto>> GetFilteredListAsync(int skipCount, int maxResultCount, string? search) =>
		reader.GetFilteredListAsync(skipCount, maxResultCount, search);

	public Task<PagedResultDto<DeductionComponentDto>> GetAllActiveAsync(PagedResultRequestDto input) =>
		reader.GetAllActiveAsync(input);

	public Task ActivateAsync(Guid id) =>
		mutationService.Value.ActivateAsync(id);

	public Task DeactivateAsync(Guid id) =>
		mutationService.Value.DeactivateAsync(id);
}
