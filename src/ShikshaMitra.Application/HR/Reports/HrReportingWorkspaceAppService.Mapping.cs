using System.Text.Json;

namespace ShikshaMitra.HR.Reports;

public partial class HrReportingWorkspaceAppService
{
	internal HrReportRunDto Map(HrReportRun run)
	{
		var result = JsonSerializer.Deserialize<HrReportingResult>(run.ResultJson, HrReportingEngine.Json)!;
		AddExportWarning("excel", run.ExcelStatus);
		AddExportWarning("pdf", run.PdfStatus);

		void AddExportWarning(string format, string status)
		{
			if (status == "Failed" && run.ExtraProperties.TryGetValue("exportError_" + format, out var message))
				result.Warnings.Add(message?.ToString() ?? "The report file could not be prepared.");
		}

		return new()
		{
			Id = run.Id,
			Name = run.Name,
			TemplateId = run.TemplateId,
			Revision = run.Revision,
			DataSource = run.DataSource,
			Status = run.Status,
			CapturedAt = run.CapturedAt,
			ExpiresAt = run.ExpiresAt,
			RowCount = run.RowCount,
			ErrorMessage = run.ErrorMessage,
			IsExpired = run.ExpiresAt <= Clock.Now,
			ExcelReady = run.ExcelReady,
			PdfReady = run.PdfReady,
			ExcelStatus = run.ExcelStatus,
			PdfStatus = run.PdfStatus,
			Parameters = JsonSerializer.Deserialize<HrReportParametersDto>(run.ParametersJson, HrReportingEngine.Json)!,
			Columns = result.Columns,
			Totals = result.Totals,
			Warnings = result.Warnings,
			Chart = result.Chart
		};
	}
}
