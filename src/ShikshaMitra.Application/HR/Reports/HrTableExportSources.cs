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

public record HrTableExportPage(List<JsonElement> Rows, long Total, int? NextOffset = null)
{
	public JsonElement Envelope { get; init; }
}

public partial class HrTableExportSources(IAbpLazyServiceProvider services) : ITransientDependency
{
	private readonly Dictionary<Guid, string?> _calendarNames = [];
	private readonly Dictionary<Guid, string?> _organizationNames = [];
	private List<HrOperationalTableRow>? _operationalRows;
	private string? _operationalQuery;
	private JsonElement _operationalEnvelope;
	private StatutoryImpactPreviewDto? _esiPopulation;
	private string? _esiQuery;
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
	{
		Converters = { new JsonStringEnumConverter() }
	};
	private T Service<T>() where T : notnull => services.LazyGetRequiredService<T>();
	public static readonly IReadOnlyDictionary<string, string[]> Fields = new Dictionary<string, string[]>
	{
		["hr-generated-report"] = [],
		["hr-policy-versions"] = ["versionNumber", "changeAction", "creationTime", "changeReason"],
		["hr-policy-assignments"] = ["target", "sourceType", "organization", "payrollPolicyName", "attendancePolicyName", "leavePolicyName", "effective", "priority", "reason", "status"],
		["hr-earning-components"] = ["earningComponentName", "description", "earningType", "calculationType", "amount", "customComponent.componentName", "visibleInPayslip"],
		["hr-deduction-components"] = ["deductionComponentName", "description", "deductionType", "calculationType", "amount", "customComponent.componentName", "visibleInPayslip"],
		["hr-attendance-import-rows"] = ["rowNumber", "employeeName", "attendanceDate", "timeIn", "timeOut", "errors", "warnings", "status", "attendanceStatus"],
		["hr-attendance-imports"] = ["fileName", "payrollMonth", "importedAt", "importedByName", "totalRows", "validRows", "invalidRows", "status", "isBatchLocked"],
		["hr-shifts"] = ["shiftName", "isActive", "startTime", "endTime"],
		["hr-document-settings"] = ["title", "documentSize", "documentTypesString"],
		["hr-employee-documents"] = ["title", "docType", "statusVal"],
		["hr-icard-templates"] = ["name", "organization", "orientation", "status"],
		["employee-icard-selection-table"] = ["fullName", "designation", "readiness"],
		["hr-self-leave-history"] = ["name", "employeeIdentifier", "submittedBy", "organization", "description", "remarks", "paidType", "appliedDate", "startDate", "endDate", "totalDays", "reason", "status"],
		["hr-pf-rules"] = ["name", "code", "employeePercentage", "employerPercentage", "contributionBasis", "wageCeiling", "effectiveFrom", "isActive"],
		["hr-professional-tax"] = ["jurisdictionCode", "effectiveFrom", "fromSalary", "toSalary", "taxAmount", "deductInCessationMonth"],
		["hr-salary-documents"] = [],
		["hr-salary-payments"] = ["employeeName", "netPay", "paidAt", "paymentReference", "maskedAccountNumber", "sheetIssue", "paymentException"],
		["hr-generated-report-history"] = ["name", "status", "period", "capturedAt", "rowCount"],
		["employee-table"] = ["roleValue", "fullName", "dob", "genderValue", "doi", "email", "mobileNo", "isTeaching", "shiftName", "organization", "statusValue"],
		["employee-onboarding-table"] = ["candidate", "position", "status", "submittedAt", "tokenExpiresAt"],
		["hr-attendance-register"] = ["employeeName", "present", "exceptions", "employeeGroup", "department", "editability"],
		["hr-manual-attendance"] = ["employeeCode", "employeeName", "fullName", "attendanceDate", "attendanceStatus", "status", "inTime", "outTime", "timeIn", "timeOut", "remarks", "errors", "warnings"],
		["payroll-monthly-workbench-table"] = ["employeeName", "payableDays", "fullGrossSalary", "grossSalary", "additionalEarnings", "totalEarnings", "totalDeduction", "netSalary", "previousMonthNetPay", "netPayDelta", "issueFilter", "status"],
		[PayrollReviewSheetSource.Table] = PayrollReviewSheetSource.Fields,
		["hr-payroll-registration-readiness"] = ["employeeCode", "employeeName", "applyPf", "pensionMember", "applyEsic", "effectiveMonth"],
		["esi-employee-impact"] = ["employeeName", "coverageDecisionLabel", "enrollmentStatus", "statutoryWages", "employeeContribution", "employerContribution", "readiness"],
		["hr-policy-calendar"] = ["name", "effective", "weeklyRule", "holidayCount", "version", "updatedAt", "status"],
		["hr-policy-payroll"] = ["name", "calendar", "modeOrThresholds", "integration", "version", "updatedAt", "status"],
		["hr-policy-attendance"] = ["name", "calendar", "modeOrThresholds", "integration", "version", "updatedAt", "status"],
		["hr-policy-leave"] = ["policyTitle", "ruleCount", "buckets", "entitlements", "controls", "updatedAt", "status"],
		["hr-leave-requests"] = ["submittedBy", "appliedDate", "name", "employeeName", "employeeIdentifier", "organization", "description", "remarks", "leavePolicyName", "paidType", "startDate", "endDate", "totalDays", "status", "reason", "appliedOn"]
	};
	public static void Validate(HrTableExportRequest request)
	{
		if (request == null || request.Columns == null || request.Columns.Any(x => x == null)) throw HrReportingEngine.Invalid("Provide a table and its data columns.");
		if (!Fields.TryGetValue(request.Table, out var allowed)) throw HrReportingEngine.Invalid("Choose a supported HR table.");
		if (request.Format is not ("excel" or "pdf") || request.Columns.Count is < 1 or > 60 || request.Columns.Any(x => (request.Table is not ("hr-generated-report" or "hr-salary-documents") && !allowed.Contains(x.Id)) || string.IsNullOrWhiteSpace(x.Label) || x.Label.Length > 128)
			|| request.Columns.Select(x => x.Id).Distinct().Count() != request.Columns.Count) throw HrReportingEngine.Invalid("Choose supported data columns and Excel or PDF.");
		if (request.Query.ValueKind != JsonValueKind.Object || request.Query.GetRawText().Length > 32768) throw HrReportingEngine.Invalid("Provide a valid table query of at most 32 KB.");
	}
	public static void ValidateForExport(HrTableExportRequest request)
	{
		Validate(request);
		// Selection query access must not admit a generic captured export or an old artifact.
		if (request.Table == "employee-icard-selection-table")
			throw HrReportingEngine.Invalid("Export selected staff through the I-card document workflow.");
		if (request.Table == PayrollReviewSheetSource.Table && ReportingCriteria(request).HasCriteria)
			throw HrReportingEngine.Invalid("A payroll review sheet must contain the exact staff selection.");
	}
	public async Task EnsureAccessAsync(HrTableExportRequest request)
	{
		Validate(request);
		if (request.Table == "hr-salary-payments")
		{
			await EnsurePaymentAccessAsync(request);
			return;
		}
		if (request.Table == "hr-generated-report")
		{
			var run = await CapturedRunAsync(request);
			_ = new HrReportingTableQuery(ReportingCriteria(request), run.Columns, run.Parameters.TimeZone);
			return;
		}
		if (request.Table == "hr-attendance-register")
		{
			await CheckScreenAccessAsync(request.Table);
			GetGroupedAttendanceRegisterInput input;
			try { input = BuildPageQuery(request, 0, 1).Deserialize<GetGroupedAttendanceRegisterInput>(Json)!; }
			catch (JsonException) { throw HrReportingEngine.Invalid("One or more table filters have an invalid value."); }
			await Service<AttendanceRegisterReader>().ValidateScopeAsync(input);
		}
		else await ReadUnfilteredAsync(request, 0, 1);
		if (ReportingCriteria(request).HasCriteria)
			_ = new HrReportingTableQuery(ReportingCriteria(request), await OperationalColumnsAsync(request), await Service<HrReportingTimeZone>().GetAsync());
	}
	private async Task<HrReportRunDto> CapturedRunAsync(HrTableExportRequest request)
	{
		var id = request.Query.TryGetProperty("runId", out var runId) && runId.ValueKind == JsonValueKind.String && runId.TryGetGuid(out var parsedId) && parsedId != Guid.Empty ? parsedId : throw HrReportingEngine.Invalid("Choose a captured report before exporting.");
		var run = await Service<IHrReportingWorkspaceAppService>().GetAsync(id);
		if (run.IsExpired) throw new Volo.Abp.BusinessException(HRErrorCodes.ReportResultExpired);
		if (run.Status != "Completed") throw new Volo.Abp.BusinessException(HRErrorCodes.ReportExportNotReady);
		if (request.Columns.Any(x => !run.Columns.Any(c => c.Id == x.Id))) throw HrReportingEngine.Invalid("Choose columns present in this captured report.");
		return run;
	}

	public async Task<List<HrReportFieldDto>> OperationalColumnsAsync(HrTableExportRequest request)
	{
		return await Task.FromResult(OperationalColumns(request));
	}

	private List<HrReportFieldDto> OperationalColumns(HrTableExportRequest request)
	{
		if (request.Table is "hr-generated-report" or "hr-generated-report-history") throw HrReportingEngine.Invalid("Use the captured reporting query for this table.");
		if (request.Table == "hr-salary-documents")
		{
			var selected = request.Query.TryGetProperty("columns", out var configured) && configured.ValueKind == JsonValueKind.Array
				? configured.Deserialize<List<string>>() ?? [] : request.Columns.Select(column => column.Id).ToList();
			var source = request.Query.GetProperty("dataSource").GetString()!;
			var fields = HrReportCatalog.GetSource(source).Fields;
			if (selected.Count is < 1 or > 60 || selected.Distinct().Count() != selected.Count || selected.Any(id => !fields.Any(field => field.Id == id)))
				throw HrReportingEngine.Invalid("Choose supported salary document columns.");
			var criteria = ReportingCriteria(request);
			var automaticDeductions = (criteria.Filters ?? []).Select(filter => filter?.Column)
				.Concat((criteria.Sorts ?? []).Select(sort => sort?.Column))
				.OfType<string>()
				.Where(HrReportCatalog.AutomaticSalaryDocumentDeductions.Contains);
			return selected.Union(automaticDeductions, StringComparer.Ordinal)
				.Select(id => fields.Single(field => field.Id == id)).ToList();
		}
		return Fields[request.Table].Select(id =>
		{
			var field = HrTableExportProjection.Field(new() { Id = id, Label = id });
			if (id is "status" or "statusVal" or "statusValue" or "isTeaching" or "employeeGroup" or "genderValue" or "paidType" or "sourceType" or "changeAction" or "earningType" or "deductionType" or "calculationType" or "contributionBasis" or "orientation" or "staffCategory" or "boardType" or "issueFilter" or "enrollmentStatus" or "attendanceStatus" or "visibleInPayslip" or "isActive" or "deductInCessationMonth" or "isBatchLocked") field.Type = "enum";
			if (id is "startTime" or "endTime" or "inTime" or "outTime" or "timeIn" or "timeOut") field.Type = "clock";
			return field;
		}).ToList();
	}
}
