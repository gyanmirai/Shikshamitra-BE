using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using System;
using System.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Finance.Fees.Collections;

[RemoteService(false)]
public class FeeCollectionAppService : ApplicationService, IFeeCollectionAppService
{
	private FeeCollectionSummaryQueryService Summary => LazyServiceProvider.LazyGetRequiredService<FeeCollectionSummaryQueryService>();
	private StudentFeeDetailsQueryService Details => LazyServiceProvider.LazyGetRequiredService<StudentFeeDetailsQueryService>();
	private CollectFeeWorkflow Collection => LazyServiceProvider.LazyGetRequiredService<CollectFeeWorkflow>();

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View)]
	public Task<PagedResultDto<FeeCollectionSummaryItemDto>> GetSummaryAsync(
		GetFeeCollectionSummaryInput input,
		CancellationToken cancellationToken = default)
		=> Summary.GetSummaryAsync(input, cancellationToken);

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View)]
	public Task<byte[]> ExportAsync(
		FeeCollectionExportRequestDto input,
		CancellationToken cancellationToken = default)
		=> Summary.ExportAsync(input, cancellationToken);

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.Add)]
	public Task<CollectFeeOutput> CollectFeeAsync(CollectFeeInput input)
		=> Collection.CollectFeeAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.Add)]
	public Task<List<FeeReceiptPreviewDto>> PreviewReceiptAsync(FeeReceiptPreviewInput input, CancellationToken cancellationToken = default)
		=> Collection.PreviewReceiptAsync(input, cancellationToken);

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View)]
	public Task<FeeCollectFormDto> GetCollectFormAsync(
		Guid studentId, Guid academicYearId, CancellationToken cancellationToken = default)
		=> Details.GetCollectFormAsync(studentId, academicYearId, cancellationToken);

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View)]
	public Task<StudentFeeDetailsDto> GetStudentFeeDetailsAsync(
		Guid studentId, Guid academicYearId, CancellationToken cancellationToken = default)
		=> Details.GetStudentFeeDetailsAsync(studentId, academicYearId, cancellationToken);
}
