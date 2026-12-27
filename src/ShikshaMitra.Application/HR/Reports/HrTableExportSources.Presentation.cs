using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Search;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Employees.Settings;
using ShikshaMitra.HR.Employees.ICards;
using ShikshaMitra.HR.Employees.Documents;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.TenantSettings;
using Volo.Abp.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Reports;

public partial class HrTableExportSources
{
	private async Task<object> ReadSalaryAsync(HrTableExportRequest request, JsonObject query)
	{
		var input = query.Deserialize<HrReportRequestDto>(Json)!;
		if (input.DataSource is not ("payroll_statement" or "payroll_register")) throw HrReportingEngine.Invalid("Choose a salary statement or payroll register.");
		var fields = HrReportCatalog.GetSource(input.DataSource).Fields;
		if (request.Columns.Any(x => !fields.Any(f => f.Id == x.Id))) throw HrReportingEngine.Invalid("Choose supported salary document columns.");
		input.Columns = (await OperationalColumnsAsync(request)).Select(x => x.Id).Append("employeeCode").Distinct().ToList();
		return await Service<IHrReportAppService>().PreviewAsync(input);
	}
	private async Task<object> ReadEsiAsync(JsonObject query, int offset, int size)
	{
		var input = query.Deserialize<StatutoryImpactPreviewRequestDto>(Json)!;
		input.Page = 0; input.PageSize = 100;
		var key = JsonSerializer.Serialize(input, Json);
		if (_esiQuery != key)
		{
			_esiPopulation = await Service<IEsiStatutoryAppService>().GetTablePopulationAsync(input);
			_esiQuery = key;
		}
		return new StatutoryImpactPreviewDto
		{
			MonthYear = _esiPopulation!.MonthYear,
			Summary = _esiPopulation.Summary,
			TotalCount = _esiPopulation.TotalCount,
			Page = offset / size,
			PageSize = size,
			Items = _esiPopulation.Items.Skip(offset).Take(size).ToList(),
			GeneratedAtUtc = _esiPopulation.GeneratedAtUtc,
			PreviewFingerprint = _esiPopulation.PreviewFingerprint
		};
	}
	private static HrReportTableQueryDto ReportingCriteria(HrTableExportRequest request) =>
		request.Query.TryGetProperty("criteria", out var criteria) ? HrReportTableQueryDto.Parse(criteria.GetRawText()) : new();
	public async Task<List<HrReportFieldDto>> ColumnsAsync(HrTableExportRequest request)
	{
		if (request.Table == "hr-salary-documents")
		{
			var source = request.Query.GetProperty("dataSource").GetString()!;
			return request.Columns.Select(x => { var field = HrReportCatalog.GetSource(source).Fields.Single(f => f.Id == x.Id); return new HrReportFieldDto { Id = x.Id, Label = x.Label, Type = field.Type == "number" && !new[] { "casualLeaveDays", "paidLeaveDays", "unpaidLeaveDays", "payableDays" }.Contains(field.Id) ? "money" : field.Type }; }).ToList();
		}
		if (request.Table != "hr-generated-report") return request.Columns.Select(HrTableExportProjection.Field).ToList();
		var run = await Service<IHrReportingWorkspaceAppService>().GetAsync(request.Query.GetProperty("runId").GetGuid());
		return request.Columns.Select(x => new HrReportFieldDto { Id = x.Id, Label = x.Label, Type = run.Columns.Single(c => c.Id == x.Id).Type }).ToList();
	}
	public async Task<Dictionary<string, decimal?>> TotalsAsync(HrTableExportRequest request, HrReportingResult result)
	{
		if (request.Table == "hr-generated-report")
		{
			var criteria = ReportingCriteria(request);
			if (!string.IsNullOrWhiteSpace(criteria.Search) || criteria.Filters.Count > 0) return [];
			var original = await Service<IHrReportingWorkspaceAppService>().GetAsync(request.Query.GetProperty("runId").GetGuid());
			return original.Totals.Where(x => result.Columns.Any(c => c.Id == x.Key)).ToDictionary(x => x.Key, x => x.Value);
		}
		var sumAllNumbers = request.Table is "payroll-monthly-workbench-table" or "esi-employee-impact" or "hr-salary-documents" or "hr-salary-payments" or "hr-attendance-register" or "hr-attendance-imports";
		if (!sumAllNumbers && request.Table != PayrollReviewSheetSource.Table) return [];
		return result.Columns.Where(x => x.Type == "money" || (sumAllNumbers && x.Type == "number")).ToDictionary(x => x.Id, x =>
		{
			var available = result.Rows.Select(row => row.GetValueOrDefault(x.Id)).Where(value => value != null).Select(value => decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out var number) ? (decimal?) number : null).Where(value => value.HasValue).ToList();
			return available.Count > 0 ? available.Sum() : null;
		});
	}
	public async Task<(string Name, HrReportParametersDto Parameters, string Context)> PresentationAsync(HrTableExportRequest request, string timezone)
	{
		var query = request.Query;
		var isSchoolPayrollRegister = request.Table == "hr-salary-documents" &&
			query.GetProperty("dataSource").GetString() == HrReportDataSources.PayrollRegister;
		var name = request.Table switch
		{
			"employee-table" => "Staff directory",
			"employee-onboarding-table" => "Staff onboarding",
			"hr-attendance-register" => "Staff attendance register",
			"hr-manual-attendance" => "Daily attendance",
			"payroll-monthly-workbench-table" => "Payroll register",
			PayrollReviewSheetSource.Table => PayrollReviewSheetSource.Title,
			"hr-payroll-registration-readiness" => "Payroll registration readiness",
			"esi-employee-impact" => "ESIC staff register",
			"hr-policy-calendar" => "Work calendars",
			"hr-policy-payroll" => "Payroll policies",
			"hr-policy-attendance" => "Attendance policies",
			"hr-policy-leave" => "Leave policies",
			"hr-leave-requests" => "Leave requests",
			"hr-generated-report-history" => "Generated reports",
			"hr-salary-documents" when isSchoolPayrollRegister => "School payroll register",
			"hr-salary-documents" => "Salary documents",
			"hr-salary-payments" => "Salary payments",
			"hr-policy-versions" => "Policy versions",
			"hr-policy-assignments" => "Policy assignments",
			"hr-earning-components" => "Earning components",
			"hr-deduction-components" => "Deduction components",
			"hr-attendance-imports" => "Attendance imports",
			"hr-shifts" => "Staff shifts",
			"hr-pf-rules" => "Provident fund rules",
			"hr-professional-tax" => "Professional tax ranges",
			"hr-document-settings" => "Staff document types",
			"hr-employee-documents" => "Staff document checklist",
			"hr-attendance-import-rows" => "Attendance import review",
			"hr-icard-templates" => "Staff identity card templates",
			"hr-self-leave-history" => "My leave history",
			_ => "HR table"
		};
		var p = new HrReportParametersDto { TimeZone = timezone };
		if (request.Table == PayrollReviewSheetSource.Table)
		{
			var sheet = await Service<PayrollReviewSheetSource>().VerifyAsync(query);
			var start = DateOnly.ParseExact(sheet.Month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
			p.FromDate = start;
			p.ToDate = start.AddMonths(1).AddDays(-1);
			p.EmployeeIds = sheet.Items.Select(x => x.EmployeeId).ToList();
			return (name, p, "Pending finalization. For payroll review only.");
		}
		if (query.TryGetProperty("academicYearId", out var year) && year.ValueKind == JsonValueKind.String && Guid.TryParse(year.GetString(), out var yearId)) p.AcademicYearId = yearId;
		if (request.Table == "hr-generated-report") { var original = await Service<IHrReportingWorkspaceAppService>().GetAsync(query.GetProperty("runId").GetGuid()); return (original.Name, original.Parameters, "Captured report rows matching table search and filters; visible ordered data columns. Original report totals are omitted for filtered exports."); }
		if (request.Table == "payroll-monthly-workbench-table" && query.TryGetProperty("runId", out var payrollRun))
		{
			var run = await Service<IPayrollPreviewRunAppService>().GetAsync(payrollRun.GetGuid());
			if (DateOnly.TryParse(run.Month + "-01", out var month)) { p.FromDate = month; p.ToDate = month.AddMonths(1).AddDays(-1); }
		}
		if (request.Table == "hr-salary-documents" && query.TryGetProperty("filters", out var filters)) query = filters;
		if (query.TryGetProperty("employeeId", out var employee) && employee.ValueKind == JsonValueKind.String && Guid.TryParse(employee.GetString(), out var employeeId)) p.EmployeeIds = [employeeId];
		if (query.TryGetProperty("employeeIds", out var staff) && staff.ValueKind == JsonValueKind.Array) p.EmployeeIds = staff.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String && x.TryGetGuid(out var id) ? id : Guid.Empty).Where(x => x != Guid.Empty).ToList();
		if (query.TryGetProperty("departments", out var departments) && departments.ValueKind == JsonValueKind.Array) p.Departments = departments.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList();
		string? Text(string key) => query.TryGetProperty(key, out var value) ? value.ToString() : null;
		if (request.Table == "hr-salary-payments")
		{
			var start = DateOnly.ParseExact(Text("monthYear") + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
			p.TimeZone = "Asia/Kolkata"; // Match the payment register's Paid on filter and display.
			p.FromDate = start;
			p.ToDate = new DateOnly(start.Year, start.Month, DateTime.DaysInMonth(start.Year, start.Month));
			return (name, p, $"Salary payments ({Text("status")}) matching the selected filters. Bank details and references are masked.");
		}
		if (DateOnly.TryParse(Text("startDate") ?? Text("fromDate") ?? Text("attendanceDate"), out var from)) p.FromDate = from;
		if (DateOnly.TryParse(Text("endDate") ?? Text("toDate") ?? Text("attendanceDate"), out var to)) p.ToDate = request.Table == "hr-salary-documents" ? new DateOnly(to.Year, to.Month, 1).AddMonths(1).AddDays(-1) : to;
		if (DateOnly.TryParse(Text("month") + "-01", out var anchor)) { p.FromDate = anchor; p.ToDate = anchor.AddMonths(1).AddDays(-1); }
		if (DateTime.TryParseExact(Text("monthYear"), "MM-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var esi)) { p.FromDate = DateOnly.FromDateTime(esi); p.ToDate = p.FromDate.Value.AddMonths(1).AddDays(-1); }
		p.IncludeDrafts = Text("includeDrafts") == "True" || Text("includeDrafts") == "true";
		if (isSchoolPayrollRegister)
		{
			var criteria = ReportingCriteria(request);
			var filtered = p.EmployeeIds.Count > 0 || p.Departments.Count > 0 || !string.IsNullOrWhiteSpace(criteria.Search) || criteria.Filters.Count > 0;
			return (name, p, filtered
				? "Included finalized payroll matching the selected filters and authorized staff scope."
				: "All finalized payroll in the authorized staff scope.");
		}
		var context = new[] { "search", "status", "employeeGroup", "department", "coverage", "readiness", "exceptionFilter", "payrollState", "isArchived", "archivedOnly" }
			.Select(key => (Key: key, Value: Text(key))).Where(x => !string.IsNullOrWhiteSpace(x.Value)).Select(x => x.Key + ": " + x.Value);
		return (name, p, "Complete authorized table; " + string.Join("; ", context));
	}
}
