using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionReportReader(AdmissionReportInquiryReader inquiries, AdmissionReportApplicationReader applications,
	AdmissionReportDocumentReader documents) : ITransientDependency
{
	public Task<string[]> ReadDocumentTypesAsync(AdmissionReportInput input) => documents.ReadTypeOptionsAsync(input);

	public Task<AdmissionReportPreviewDto> ReadAsync(AdmissionReportInput input) => input.ReportType switch
	{
		"Inquiry" => inquiries.ReadAsync(input),
		"Applications" => applications.ReadApplicationsAsync(input),
		"Decisions" => applications.ReadDecisionsAsync(input),
		"Documents" => documents.ReadAsync(input),
		"Overview" => applications.ReadOverviewAsync(input),
		_ => throw new BusinessException(AdmissionReportCriteria.InvalidCode)
	};
}
