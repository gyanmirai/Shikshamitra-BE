using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.SettingManagement;

namespace ShikshaMitra.HR.Reports;

public partial class HrReportingWorkspaceAppService
{
	internal HrReportRunDto Map(HrReportRun run)
	{
		var result = JsonSerializer.Deserialize<HrReportingResult>(run.ResultJson, HrReportingEngine.Json)!;
		foreach (var format in new[] { "excel", "pdf" }) if ((format == "excel" ? run.ExcelStatus : run.PdfStatus) == "Failed" && run.ExtraProperties.TryGetValue("exportError_" + format, out var message)) result.Warnings.Add(message?.ToString() ?? "The report file could not be prepared.");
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
