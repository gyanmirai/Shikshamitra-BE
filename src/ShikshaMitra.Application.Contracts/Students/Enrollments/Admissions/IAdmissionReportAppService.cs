using System;
using System.Threading.Tasks;
using ShikshaMitra.Common.Files;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public interface IAdmissionReportAppService : IApplicationService
{
	Task<AdmissionReportOptionsDto> GetOptionsAsync(Guid academicYearId);
	Task<string[]> GetDocumentTypesAsync(Guid academicYearId, string documentSection);
	Task<AdmissionReportPreviewDto> PreviewAsync(AdmissionReportInput input);
	Task<AdmissionReportJobDto> CreateAsync(AdmissionReportInput input);
	Task<PagedResultDto<AdmissionReportJobDto>> GetListAsync(AdmissionReportHistoryInput input);
	Task<FileDownloadResult> DownloadAsync(Guid id);
}
