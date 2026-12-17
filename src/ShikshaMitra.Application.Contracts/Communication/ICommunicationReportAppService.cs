using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Communication;

public interface ICommunicationReportAppService : IApplicationService
{
	Task<CommunicationReportOptions> GetOptionsAsync(Guid academicYearId);
	Task<CommunicationReportPreview> PreviewAsync(CommunicationReportRequest request);
	Task<CommunicationReportQueued> CreateExportAsync(CommunicationReportRequest request);
	Task<IReadOnlyList<CommunicationReportExport>> GetExportsAsync(Guid academicYearId);
	Task<CommunicationReportFile> DownloadAsync(Guid academicYearId, Guid jobId);
}
