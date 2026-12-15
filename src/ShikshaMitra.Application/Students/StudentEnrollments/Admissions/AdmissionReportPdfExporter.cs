using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Reports;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionReportPdfExporter(AcademicReportIdentityService identity, AcademicPdfService renderer) : ITransientDependency
{
	public async Task<byte[]> GenerateAsync(AdmissionReportInput input, List<string> columns,
		List<Dictionary<string, string?>> rows, Dictionary<string, int>? summary)
	{
		var report = new AcademicReportPreviewDto
		{
			ReportType = AdmissionReportAppService.ReportTitle(input.ReportType),
			TotalCount = rows.Count,
			Columns = columns.Select(column => new AcademicReportColumnDto { Id = column, Label = column }).ToList(),
			Rows = rows,
			NormalizedFilters = new() { AcademicYearId = input.AcademicYearId, ClassIds = input.StandardId is Guid standard ? [standard] : null }
		};

		await identity.PrepareAsync(report, input.BoardId, input.MediumId);

		if (summary is not { Count: > 0 })
			return renderer.GenerateTabularReportPdf(report, "Admissions Report", []);
		if (input.ReportType != "Overview")
			return renderer.GenerateTabularReportPdf(report, "Admissions Report", [new("Summary", summary.ToArray())]);

		var totals = new AcademicPdfService.SummarySection("Activity totals",
			summary.Where(count => !AdmissionReportCriteria.IsQueueMetric(count.Key)).ToArray());
		var queue = new AcademicPdfService.SummarySection("Current queue",
			summary.Where(count => AdmissionReportCriteria.IsQueueMetric(count.Key)).ToArray(), Inline: true);
		return renderer.GenerateTabularReportPdf(report, "Admissions Report", [queue], totals);
	}
}
