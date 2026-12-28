using ShikshaMitra.Common;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Security.UserScope;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Reports;

public partial class HrReportGenerator
{
	private async Task<HrReportPreviewDto> GenerateForScopeAsync(
		HrReportRequestDto input,
		UserScopeContext scope,
		bool exportAllRows)
	{
		var source = ResolveSource(input);
		var rowSourceReader = services.LazyGetRequiredService<HrReportRowSourceReader>();
		var rowResult = await rowSourceReader.BuildRowsResultAsync(source, input, scope, exportAllRows);
		var rows = rowResult.IsDatabaseBacked
			? rowResult.Rows
			: HrReportRequestProcessor.ShapeRows(rowResult.Rows, input);

		var totalCount = rowResult.IsDatabaseBacked ? rowResult.TotalCount : rows.Count;
		if (exportAllRows && totalCount > HrReportRequestProcessor.MaxExportRows) throw HrReportingEngine.Invalid("This legacy export exceeds its row limit. Use the complete table export or narrow its filters.");
		var columns = HrReportCatalog.ResolveColumns(source, input, rows);
		var pageRows = exportAllRows
			? rows
			: rowResult.IsDatabaseBacked
				? rows
				: rows.Skip((input.Page - 1) * input.PageSize).Take(input.PageSize).ToList();
		var warnings = HrReportPreviewPresentation.BuildWarnings(
			source,
			input,
			exportAllRows,
			totalCount,
			rowResult.IsDatabaseBacked);

		warnings.AddRange(rowResult.Warnings);
		var salaryDocument = source is HrReportDataSources.PayrollStatement or HrReportDataSources.PayrollRegister;
		var settings = salaryDocument
			? await services.LazyGetRequiredService<IRepository<PayslipSettings, Guid>>().FindAsync(x => x.TenantId == currentTenant.Id)
			: null;
		var options = settings?.GetPresentation() ?? new ShikshaMitra.HR.Payroll.SalarySlips.SalaryDocumentPresentation();
		options = options with { LogoBlobName = null };
		var school = salaryDocument ? services.LazyGetRequiredService<PayrollDocumentSchoolService>() : null;
		var identity = school == null ? null : await school.ReadAsync();
		var logo = school == null ? null : await school.LogoAsync();
		return new HrReportPreviewDto
		{
			Branding = identity == null ? null : new(settings?.PresentationVersionId ?? Guid.Empty, identity.Name, identity.Address, options,
				logo == null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(logo))),
			LogoBytes = logo,
			TotalsLabel = exportAllRows ? "Totals for exported rows" : "Totals for all available payroll in the selected period",
			Totals = salaryDocument ? exportAllRows ? PayrollSalaryDocumentTotals.Sum(pageRows) : rowResult.Totals ?? PayrollSalaryDocumentTotals.Sum(pageRows) : new(),
			DataSource = source,
			ReportType = string.IsNullOrWhiteSpace(input.ReportType) ? HrReportCatalog.GetSource(source).Label : input.ReportType,
			TotalCount = totalCount,
			Page = input.Page,
			PageSize = input.PageSize,
			Columns = columns,
			Rows = pageRows.Select(row => columns.ToDictionary(column => column.Id, column => row.GetValueOrDefault(column.Id))).ToList(),
			NormalizedFilters = input.Filters,
			QueryWarnings = warnings,
			Chart = HrReportPreviewPresentation.BuildChartPreview(input, rows)
		};
	}
}
