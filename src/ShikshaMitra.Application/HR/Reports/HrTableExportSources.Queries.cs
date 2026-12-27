using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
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
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.TenantSettings;
using Volo.Abp.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Reports;

public partial class HrTableExportSources
{
	private async Task<HrTableExportPage> ReadUnfilteredAsync(HrTableExportRequest request, int offset, int size,
		Func<GetGroupedAttendanceRegisterInput, Task<GroupedAttendanceRegisterResponse>>? readAttendancePage = null,
		Func<GetTakeAttendanceDayInput, Task<TakeAttendanceDayResponse>>? readManualAttendancePage = null,
		bool includeEnvelope = true)
	{
		Validate(request);
		await CheckScreenAccessAsync(request.Table);
		if (request.Table == "hr-generated-report")
			return await ReadCapturedReportAsync(request, offset, size);
		if (request.Table == "hr-generated-report-history")
		{
			var history = await Service<IHrReportingWorkspaceAppService>().GetRunsAsync(offset, size, ReportingCriteria(request));
			return new(history.Items.Select(x => JsonSerializer.SerializeToElement(x, Json)).ToList(), offset + size + (history.HasMore ? 1 : 0), offset + size);
		}
		if (request.Table == PayrollReviewSheetSource.Table)
		{
			var review = await Service<PayrollReviewSheetSource>().VerifyAsync(request.Query);
			return new(review.Items.Skip(offset).Take(size).Select(item => JsonSerializer.SerializeToElement(item, Json)).ToList(), review.Items.Count);
		}
		var query = BuildPageQuery(request, offset, size);
		var response = await ReadSourceAsync(request, query, offset, size, readAttendancePage, readManualAttendancePage);
		var root = JsonSerializer.SerializeToElement(response, Json);
		var items = root.TryGetProperty("items", out var found) ? found : root.TryGetProperty("employees", out found) ? found : root.TryGetProperty("rows", out found) ? found : default;
		if (items.ValueKind != JsonValueKind.Array) throw HrReportingEngine.Invalid("This table source did not return a complete page contract.");
		var rows = items.EnumerateArray().ToList();
		if (request.Table is "hr-policy-payroll" or "hr-policy-attendance" or "hr-icard-templates")
			await PopulateLabelsAsync(request.Table, rows);
		return new(rows, root.GetProperty("totalCount").GetInt64()) { Envelope = includeEnvelope ? JsonSerializer.SerializeToElement(response, JsonSerializerOptions.Web) : default };
	}

	private async Task CheckScreenAccessAsync(string table)
	{
		// These legacy readers enforce view access in their HTTP controllers.
		// Reapply the exact screen policy because exports call the reader directly.
		var screenPermission = table switch
		{
			"hr-attendance-register" => ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View,
			"hr-earning-components" => ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsEarningComponents.View,
			"hr-deduction-components" => ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsDeductionComponents.View,
			"hr-shifts" => ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_Setting_ShiftManagement.View,
			"hr-pf-rules" => ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsPfRule.View,
			"hr-professional-tax" => ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsProfessionalTax.View,
			_ => null
		};
		if (screenPermission != null) await Service<IAuthorizationService>().CheckAsync(screenPermission);
		if (table is ("hr-attendance-imports" or "hr-attendance-import-rows") &&
			!await Service<IAuthorizationService>().IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_BiometricAttendance.View))
			await Service<IAuthorizationService>().CheckAsync(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_MarkAttendance.View);
	}

	private async Task<HrTableExportPage> ReadCapturedReportAsync(HrTableExportRequest request, int offset, int size)
	{
		var run = await CapturedRunAsync(request);
		var id = run.Id;
		var service = Service<IHrReportingWorkspaceAppService>();
		var criteria = ReportingCriteria(request);
		var page = await service.GetRowsAsync(id, offset / size + 1, size, criteria);
		return new(page.Rows.Select(x => JsonSerializer.SerializeToElement(x, Json)).ToList(), page.TotalCount);
	}

	internal async Task<(Guid Id, HrReportingTableQuery Query)?> AuthorizeCaptureAsync(HrTableExportRequest request)
	{
		if (request.Table != "hr-generated-report") return null;
		ValidateForExport(request);
		await CheckScreenAccessAsync(request.Table);
		var run = await CapturedRunAsync(request);
		return (run.Id, new HrReportingTableQuery(ReportingCriteria(request), run.Columns, run.Parameters.TimeZone));
	}

	private static JsonObject BuildPageQuery(HrTableExportRequest request, int offset, int size)
	{
		var q = JsonNode.Parse(request.Query.GetRawText())!.AsObject();
		foreach (var entry in q.ToList())
			if (entry.Value is JsonValue value && value.TryGetValue<string>(out var text) && string.IsNullOrWhiteSpace(text)) q.Remove(entry.Key);
		if (request.Table is "hr-shifts" or "hr-professional-tax") q.Remove("sorting");
		if (request.Table == "hr-shifts") q["sorting"] = "ShiftName asc, Id asc";
		if (request.Table == "hr-professional-tax") q["sorting"] = "JurisdictionCode asc, EffectiveFrom asc, FromSalary asc, Id asc";
		q["skipCount"] = offset;
		q["maxResultCount"] = size;
		q["page"] = offset / size + 1;
		q["pageSize"] = size;
		return q;
	}

	private async Task<object> ReadSourceAsync(HrTableExportRequest request, JsonObject q, int offset, int size,
		Func<GetGroupedAttendanceRegisterInput, Task<GroupedAttendanceRegisterResponse>>? readAttendancePage,
		Func<GetTakeAttendanceDayInput, Task<TakeAttendanceDayResponse>>? readManualAttendancePage)
	{
		T Input<T>()
		{
			try { return q.Deserialize<T>(Json) ?? throw HrReportingEngine.Invalid("Provide valid table filters."); }
			catch (JsonException) { throw HrReportingEngine.Invalid("One or more table filters have an invalid value."); }
		}
		Guid RequiredId(string key) => Guid.TryParse(q[key]?.ToString(), out var id) && id != Guid.Empty ? id : throw HrReportingEngine.Invalid($"Choose a valid {key} before exporting.");
		Guid? OptionalId(string key) => q[key] == null ? null : RequiredId(key);
		return request.Table switch
		{
			"hr-policy-versions" => await Service<IHrPolicyVersionAppService>().GetListAsync(q["policyType"]?.ToString() ?? "", RequiredId("policyId"), Input<PagedAndSortedResultRequestDto>(), q["search"]?.ToString(), q["action"]?.ToString()),
			"hr-policy-assignments" => await Service<IHrPolicyAssignmentAppService>().GetListAsync(Input<PolicyListRequestDto>()),
			"hr-earning-components" => await Service<IEarningComponentAppService>().GetFilteredListAsync(offset, size, q["search"]?.ToString()),
			"hr-deduction-components" => await Service<IDeductionComponentAppService>().GetFilteredListAsync(offset, size, q["search"]?.ToString()),
			"hr-attendance-import-rows" => await Service<IAttendanceImportLogAppService>().GetRowsAsync(RequiredId("importId"), Input<GetAttendanceImportRowsInput>()),
			"hr-attendance-imports" => await Service<IAttendanceImportLogAppService>().GetListAsync(Input<GetAttendanceImportLogListInput>()),
			"hr-shifts" => await Service<IEmployeeWorkShiftAppService>().GetListAsync(Input<PagedAndSortedResultRequestDto>()),
			"hr-document-settings" => await Service<IDocumentSettingAppService>().GetDocumentListAsync(offset / size + 1, size),
			"hr-employee-documents" => await Service<IEmployeeDocumentAppService>().GetChecklistAsync(RequiredId("employeeId"), offset / size + 1, size, q["search"]?.ToString()),
			"hr-icard-templates" => await Service<IEmployeeICardTemplateAppService>().GetListAsync(OptionalId("academicYearId"), OptionalId("mediumStageId"), offset / size + 1, size, q["search"]?.ToString()),
			"hr-self-leave-history" => await Service<ILeaveManagementAppService>().GetMyListAsync(Input<LeaveManagementGetListInput>()),
			"hr-pf-rules" => await Service<IProvidentFundAppService>().GetFilteredListAsync(offset, size, q["search"]?.ToString()),
			"hr-professional-tax" => await Service<IProfessionalTaxAppService>().GetListAsync(Input<PagedAndSortedResultRequestDto>()),
			"employee-table" or "employee-icard-selection-table" => await Service<IEmployeeSearchAppService>().GetFilteredListAsync(Input<GetEmployeeListInput>()),
			"employee-onboarding-table" => await Service<IEmployeeApplicationAppService>().GetListAsync(Input<GetEmployeeApplicationListInput>()),
			"hr-attendance-register" when readAttendancePage != null => await readAttendancePage(Input<GetGroupedAttendanceRegisterInput>()),
			"hr-attendance-register" => await Service<AttendanceRegisterReader>()
				.GetGroupedCoreAsync(Input<GetGroupedAttendanceRegisterInput>(), includeTiming: false),
			"hr-manual-attendance" when readManualAttendancePage != null => await readManualAttendancePage(Input<GetTakeAttendanceDayInput>()),
			"hr-manual-attendance" => await Service<ITakeAttendanceAppService>().GetDayAsync(Input<GetTakeAttendanceDayInput>()),
			"payroll-monthly-workbench-table" when q["month"] != null => await ReadRegisterAsync(q, OptionalId("academicYearId"), offset, size),
			"payroll-monthly-workbench-table" => await Service<IPayrollPreviewRunAppService>().GetEmployeesAsync(RequiredId("runId"), new PayrollPreviewPageInput { Page = offset / size, PageSize = size, Search = q["search"]?.ToString() }),
			"hr-payroll-registration-readiness" => await Service<IEmployeeStatutoryProfileAppService>().GetReadinessAsync(q["month"]?.ToString(), offset / size + 1, size, q["search"]?.ToString()),
			"esi-employee-impact" => await ReadEsiAsync(q, offset, size),
			"hr-policy-calendar" => await Service<IWorkCalendarPolicyAppService>().GetListAsync(Input<PolicyListRequestDto>()),
			"hr-policy-payroll" => await Service<IPayrollPolicyAppService>().GetListAsync(Input<PolicyListRequestDto>()),
			"hr-policy-attendance" => await Service<IAttendancePolicyAppService>().GetListAsync(Input<PolicyListRequestDto>()),
			"hr-policy-leave" => await Service<ILeavePolicyAppService>().GetListByAcademicYearIdAsync(RequiredId("academicYearId"), offset / size + 1, size, q["search"]?.ToString(), q["archivedOnly"]?.GetValue<bool>()),
			"hr-leave-requests" => await Service<ILeaveManagementAppService>().GetListAsync(Input<LeaveManagementGetListInput>()),
			"hr-salary-documents" => await ReadSalaryAsync(request, q),
			"hr-salary-payments" => await ReadPaymentsAsync(request, q, offset, size),
			_ => throw HrReportingEngine.Invalid("Choose a supported HR table.")
		};
	}

	private Task<RunPayrollResponse> ReadRegisterAsync(JsonObject q, Guid? academicYearId, int offset, int size) =>
		Service<IPayrollPreviewRunAppService>().GetRegisterAsync(new PayrollRegisterInput
		{
			Month = q["month"]!.ToString(), AcademicYearId = academicYearId,
			Page = offset / size, PageSize = size, Search = q["search"]?.ToString(),
			Sort = q["sort"]?.ToString(), Descending = q["descending"]?.GetValue<bool>() == true,
			ReviewState = q["reviewState"]?.ToString(), IssueClass = q["issueClass"]?.ToString(), IssueCode = q["issueCode"]?.ToString()
		});

	private async Task PopulateLabelsAsync(string table, List<JsonElement> rows)
	{
		for (var index = 0; index < rows.Count; index++)
		{
			var node = JsonNode.Parse(rows[index].GetRawText())!.AsObject();
			if (table == "hr-icard-templates")
			{
				if (Guid.TryParse(node["mediumStageId"]?.ToString(), out var organizationId))
				{
					if (!_organizationNames.ContainsKey(organizationId)) _organizationNames[organizationId] = (await Service<IRepository<EducationMediumStage, Guid>>().FindAsync(organizationId))?.Name;
					node["organization"] = _organizationNames[organizationId] ?? "Unavailable organization";
				}
				else node["organization"] = "All organizations";
			}
			else if (Guid.TryParse(node["workCalendarPolicyId"]?.ToString(), out var calendarId))
			{
				if (!_calendarNames.ContainsKey(calendarId)) _calendarNames[calendarId] = (await Service<IWorkCalendarPolicyAppService>().GetAsync(calendarId)).Name;
				node["workCalendarPolicyName"] = _calendarNames[calendarId];
			}
			rows[index] = JsonSerializer.SerializeToElement(node, Json);
		}
	}
}
