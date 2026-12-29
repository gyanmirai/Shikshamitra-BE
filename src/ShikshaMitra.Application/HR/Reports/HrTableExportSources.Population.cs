using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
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

using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Reports;

public partial class HrTableExportSources
{
	private CapturedRegisterPages? _capturedAttendanceRegister;
	internal static int CapturePageSize(string table) =>
		table == "employee-table" ? Math.Min(1000, LimitedResultRequestDto.MaxMaxResultCount) : 100;

	public async Task<HrTableExportPage> ReadAsync(HrTableExportRequest request, int offset, int size, bool capturePopulation = false)
	{
		Validate(request);
		// Payment criteria and paging belong to the authoritative payment reader.
		if (request.Table == "hr-salary-payments")
			return await ReadUnfilteredAsync(request, offset, size);
		var criteria = ReportingCriteria(request);
		if (capturePopulation && !criteria.HasCriteria && criteria.Search is { Length: <= 256 }
			&& request.Table is ("employee-table" or "employee-icard-selection-table" or "hr-attendance-register"))
		{
			Func<GetGroupedAttendanceRegisterInput, Task<GroupedAttendanceRegisterResponse>>? reader =
				request.Table == "hr-attendance-register" ? Service<AttendanceRegisterReader>().GetGroupedAsync : null;
			var nativePage = await ReadUnfilteredAsync(request, offset, size, reader);
			if (nativePage.Total > HrReportingEngine.MaximumPopulation)
				throw new Volo.Abp.BusinessException(HRErrorCodes.ReportPopulationTooLarge);
			if (nativePage.Total == 0)
			{
				var envelope = JsonNode.Parse(nativePage.Envelope.GetRawText())!.AsObject();
				envelope["totalPages"] = 1;
				return nativePage with { Envelope = JsonSerializer.SerializeToElement(envelope) };
			}
			return nativePage;
		}
		async Task<GroupedAttendanceRegisterResponse> ReadAttendancePageAsync(GetGroupedAttendanceRegisterInput input)
		{
			if (_capturedAttendanceRegister == null)
			{
				if (!capturePopulation) input.IncludeDays = false;
				_capturedAttendanceRegister = await Service<AttendanceRegisterReader>().CaptureGroupedPagesAsync(input, HrReportingEngine.MaximumPopulation);
			}
			return _capturedAttendanceRegister.Page(input.SkipCount, input.MaxResultCount);
		}
		if (!capturePopulation && request.Table == "hr-attendance-register" && !criteria.HasCriteria)
		{
			if (offset == 0) _capturedAttendanceRegister = null;
			return await ReadUnfilteredAsync(request, offset, size, ReadAttendancePageAsync, includeEnvelope: false);
		}
		if (request.Table is "hr-generated-report" or "hr-generated-report-history" || (!capturePopulation && !criteria.HasCriteria))
			return await ReadUnfilteredAsync(request, offset, size, includeEnvelope: request.Table != "employee-table");
		var key = request.Table + request.Query.GetRawText();
		if (_operationalQuery != key)
		{
			// Capture through the owning authorized reader. Never apply criteria to just its first page.
			// A failed/incomplete capture returns an error, never a plausible partial result.
			var columns = await OperationalColumnsAsync(request);
			var timezone = await Service<HrReportingTimeZone>().GetAsync();
			var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(new DateTimeOffset(Service<IClock>().Now.ToUniversalTime()), TimeZoneInfo.FindSystemTimeZoneById(timezone)).DateTime);
			var engine = new HrReportingTableQuery(criteria, columns, timezone);
			if (capturePopulation && request.Table == "employee-onboarding-table" &&
				size <= LimitedResultRequestDto.MaxMaxResultCount && engine.OnboardingPage() is { } onboarding)
			{
				GetEmployeeApplicationListInput native;
				try { native = BuildPageQuery(request, offset, size).Deserialize<GetEmployeeApplicationListInput>(Json)!; }
				catch (JsonException) { throw HrReportingEngine.Invalid("One or more table filters have an invalid value."); }
				onboarding.Search = native.Search;
				onboarding.Status = native.Status;
				onboarding.SkipCount = offset;
				onboarding.MaxResultCount = size;
				var result = await Service<IEmployeeApplicationAppService>().GetListAsync(onboarding);
				return new(result.Items.Select(item => JsonSerializer.SerializeToElement(item, Json)).ToList(), result.TotalCount)
				{
					Envelope = JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web)
				};
			}
			var all = new List<HrOperationalTableRow>();
			var next = 0;
			var capturedCount = 0;
			_capturedAttendanceRegister = null;
			Func<int, int, Task<TakeAttendanceDayResponse>>? manualAttendancePage = null;
			async Task<TakeAttendanceDayResponse> ReadManualAttendancePageAsync(GetTakeAttendanceDayInput input)
			{
				if (manualAttendancePage == null)
				{
					await Service<IAuthorizationService>().CheckAsync(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_MarkAttendance.View);
					manualAttendancePage = await Service<TakeAttendanceDayReader>().PreparePagesAsync(input);
				}
				return await manualAttendancePage(input.SkipCount, input.MaxResultCount);
			}
			long? expected = null;
			var pageSize = CapturePageSize(request.Table);
			while (true)
			{
				Service<Volo.Abp.Threading.ICancellationTokenProvider>().Token.ThrowIfCancellationRequested();
				var page = await ReadUnfilteredAsync(request, next, pageSize,
					request.Table == "hr-attendance-register" ? ReadAttendancePageAsync : null,
					request.Table == "hr-manual-attendance" ? ReadManualAttendancePageAsync : null);
				if (page.Total > HrReportingEngine.MaximumPopulation) throw new Volo.Abp.BusinessException(HRErrorCodes.ReportPopulationTooLarge);
				expected ??= page.Total;
				var raw = HrOperationalTableQuery.Items(page.Envelope);
				if (page.Total != expected || page.Rows.Count != raw.Count)
					throw HrReportingEngine.Invalid("The table population changed during capture. Retry the query.");
				if (next == 0) _operationalEnvelope = page.Envelope;
				capturedCount += raw.Count;
				all.AddRange(page.Rows.Select((row, index) => new HrOperationalTableRow(row, raw[index],
					columns.ToDictionary(column => column.Id, column => HrTableExportProjection.QueryValue(request.Table, column, row, raw[index], today))))
					.Where(row => engine.Matches(row.Values)));
				next = page.NextOffset ?? next + page.Rows.Count;
				if (next >= page.Total) break;
				if (page.Rows.Count < pageSize || next > HrReportingEngine.MaximumPopulation) throw HrReportingEngine.Invalid("The table source returned an incomplete population. Retry the query.");
			}
			if (capturedCount != expected) throw HrReportingEngine.Invalid("The table source returned an incomplete population. Retry the query.");
			_operationalRows = engine.Order(all, row => row.Values).ToList();
			_operationalQuery = key;
		}
		var matching = _operationalRows ?? throw HrReportingEngine.Invalid("The table population was not captured. Retry the query.");
		var selected = matching.Skip(offset).Take(size).ToList();
		var response = HrOperationalTableQuery.Envelope(request.Table, _operationalEnvelope, selected, matching, offset, size,
			await OperationalColumnsAsync(request), includeSalaryTotals: capturePopulation);
		if (capturePopulation && request.Table == "hr-attendance-register" && _capturedAttendanceRegister is { } register &&
			(!request.Query.TryGetProperty("includeDays", out var includeDays) || includeDays.ValueKind != JsonValueKind.False))
		{
			var envelope = JsonNode.Parse(response.GetRawText())!.AsObject();
			var items = envelope["items"]!.AsArray();
			var employeeIds = items.Select(item => item!["employeeId"]!.GetValue<Guid>()).ToHashSet();
			var dates = await register.Enrich(employeeIds);
			var dayListType = (JsonTypeInfo<List<AttendanceRegisterRowDto>>)JsonSerializerOptions.Web.GetTypeInfo(typeof(List<AttendanceRegisterRowDto>));
			foreach (var item in items)
				item!["days"] = JsonValue.Create(dates[item["employeeId"]!.GetValue<Guid>()], dayListType);
			response = JsonSerializer.SerializeToElement(envelope);
		}
		return new(selected.Select(row => row.Export).ToList(), matching.Count)
		{
			Envelope = response
		};
	}
}
