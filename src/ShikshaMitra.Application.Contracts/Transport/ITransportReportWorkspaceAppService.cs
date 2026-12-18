using System;
using System.Threading.Tasks;
using ShikshaMitra.Common.Files;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Transport;

public interface ITransportReportWorkspaceAppService
{
	Task<TransportReportOptionsDto> GetOptionsAsync(Guid academicYearId, Guid academicMediumId);
	Task<TransportReportPreviewDto> PreviewAsync(TransportReportRequestDto input);
	Task<TransportReportJobDto> CreateAsync(TransportReportRequestDto input);
	Task<PagedResultDto<TransportReportJobDto>> GetListAsync(TransportReportHistoryInput input);
	Task<FileDownloadResult> DownloadAsync(Guid id);
}
