using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegisterProjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterRowReader(
	IEmployeeAttendanceRepository employeeAttendanceRepository,
	Lazy<HrEmployeeScopeQueryService> hrEmployeeScopeQueryService,
	AttendanceRegisterLookupReader lookupReader,
	IAttendanceSummaryCalendarReader summaryCalendar,
	Lazy<AttendanceCaptureModeReadLookupReader> captureModes,
	AttendanceRegisterRowProjectionBuilder rowProjectionBuilder,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	internal AttendanceRegisterLookupReader Lookups { get; } = lookupReader;

	internal async Task<List<RegisterProjection>> BuildRowsAsync(
		GetAttendanceRegisterInput input,
		DateOnly startDate,
		DateOnly endDate,
		UserScopeContext scope,
		IReadOnlyCollection<Guid>? selectedEmployeeIds = null,
		bool includeWeeklyOffs = false) =>
		(await LoadBatchesAsync(input, startDate, endDate, scope, selectedEmployeeIds, includeWeeklyOffs))
			.Rows.SelectMany(rows => rows).ToList();

	internal async Task<RegisterBatches> LoadBatchesAsync(
		GetAttendanceRegisterInput input,
		DateOnly startDate,
		DateOnly endDate,
		UserScopeContext scope,
		IReadOnlyCollection<Guid>? selectedEmployeeIds = null,
		bool includeWeeklyOffs = false,
		bool aggregate = false)
	{
		var (employees, yearStageNames) = await BuildFilteredEmployeesAsync(input, startDate, endDate, scope);
		RegisterReadDiagnostics.Mark(RegisterPhase.Roster);
		if (selectedEmployeeIds != null) { var selected = selectedEmployeeIds.ToHashSet(); employees = employees.Where(x => selected.Contains(x.EmployeeId)).ToList(); }
		var batches = await LoadEmployeesAsync(input, startDate, endDate, employees, includeWeeklyOffs, aggregate);
		return batches with { YearStageNames = yearStageNames };
	}

	internal async IAsyncEnumerable<List<RegisterProjection>> ReportBatchesAsync(
		GetAttendanceRegisterInput input, DateOnly startDate, DateOnly endDate, UserScopeContext scope,
		Guid[] staffIds, Func<Task>? ensureActive)
	{
		var selected = staffIds.ToHashSet();
		var (employees, _) = await BuildFilteredEmployeesAsync(input, startDate, endDate, scope);
		// Keep staff together in register order and release each window's calendar and punches before the next.
		var size = Math.Max(1, 2000 / (endDate.DayNumber - startDate.DayNumber + 1));
		foreach (var staff in employees.Where(e => selected.Contains(e.EmployeeId)).Chunk(500))
		{
			using var report = await Lookups.OpenReportCalendarAsync(staff.Select(e => e.EmployeeId).ToArray(), startDate, endDate);
			foreach (var window in staff.Chunk(size))
			{
				if (ensureActive != null) await ensureActive();
				var batch = await LoadEmployeesAsync(input, startDate, endDate, [.. window], true, false, report);
				yield return batch.Rows.SelectMany(rows => rows).ToList();
			}
		}
	}

	private async Task<RegisterBatches> LoadEmployeesAsync(GetAttendanceRegisterInput input,
		DateOnly startDate, DateOnly endDate, List<EmployeeProjection> employees, bool includeWeeklyOffs, bool aggregate,
		AttendanceRegisterLookupReader.ReportCalendar? report = null)
	{
		if (employees.Count == 0)
		{
			return new([], [], []);
		}

		var summaryOnly = input is GetGroupedAttendanceRegisterInput { IncludeDays: false };
		// These rows supply register views and reports. Corrections load their own writable records.
		using var tracking = employeeAttendanceRepository.DisableTracking();
		var employeeIds = employees.Select(x => x.EmployeeId).ToList();
		var attendanceQuery = Period(await employeeAttendanceRepository.GetQueryableAsync(), startDate, endDate);
		var dates = Enumerable.Range(0, endDate.DayNumber - startDate.DayNumber + 1)
			.Select(offset => startDate.AddDays(offset))
			.ToList();
		// An expansion gets its own live proof. It still needs the actual policy and
		// weekly schedule for every date, even when the holiday names agree.
		var expansion = input is GetGroupedAttendanceRegisterInput { IncludeDays: true, EmployeeId: not null };
		var shared = (aggregate && summaryOnly || expansion) && !includeWeeklyOffs && report == null
			? await summaryCalendar.TryReadSharedAsync(startDate, endDate)
			: null;
		RegisterReadDiagnostics.Mark(RegisterPhase.Shared);
		var (calendarLookup, sharedMode) = summaryOnly && shared != null
			? (new Dictionary<(Guid, DateOnly), RegisterCalendarDay>(), shared.Mode)
			: await Lookups.BuildRosterCalendarAsync(employees, dates, includeWeeklyOffs, summaryOnly, report, shared, expansion);
		RegisterReadDiagnostics.Mark(RegisterPhase.Calendar);
		var roster = employees;
		RegisterSummaries? summaries = null;
		if (aggregate && summaryOnly && input.Status is null && input.PayrollState == AttendanceRegisterPayrollState.All)
		{
			// A partial employment period or a remark-only match needs the existing day filter.
			var search = input.Search?.Trim();
			var wholePeriod = employees.Where(e => IsEmployeeEligibleOnDate(e, startDate) && IsEmployeeEligibleOnDate(e, endDate)
				&& (string.IsNullOrEmpty(search) || MatchesSearch(e, search))).ToDictionary(e => e.EmployeeId);
			if (wholePeriod.Count > 0)
			{
				summaries = await LoadSummariesAsync(attendanceQuery, wholePeriod, dates, calendarLookup, sharedMode, shared?.Holidays);
				employees = employees.Where(e => !wholePeriod.ContainsKey(e.EmployeeId)).ToList();
			}
		}

		var dailyIds = employees.Select(x => x.EmployeeId).ToArray();
		var attendanceByEmployeeDate = dailyIds.Length == 0 ? [] : await LoadLatestPunchesAsync(
			Daily(attendanceQuery, dailyIds), summaryOnly, !string.IsNullOrWhiteSpace(input.Search), report != null);
		RegisterReadDiagnostics.Mark(RegisterPhase.Punches);
		// Combine incomplete marks from the SQL aggregate and the day-filtered subset.
		// A detail read still needs capture settings on every date, even unmarked days.
		Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceCaptureMode> captureModeLookup;
		if (summaryOnly)
		{
			captureModeLookup = input.Status is null or EmployeeAttendanceStatusType.Present
				? await ResolveSummaryModesAsync(roster, summaries, attendanceByEmployeeDate.Values, sharedMode)
				: [];
		}
		else if (expansion && (shared != null || sharedMode.HasValue) && calendarLookup.Values.All(day => day.Policy != null))
		{
			// The full dated attendance resolution already selected the capture policy.
			captureModeLookup = calendarLookup.ToDictionary(pair => pair.Key, pair => pair.Value.Policy!.CaptureMode);
		}
		else
		{
			captureModeLookup = report != null
				? await ResolveMissingPunchCaptureModesAsync(attendanceByEmployeeDate.Values)
				: await captureModes.Value.ResolveForDatesAsync(employeeIds, dates);
		}
		RegisterReadDiagnostics.Mark(RegisterPhase.Capture);
		if (employees.Count == 0) return new(employeeIds, dates, [], summaries);

		// Only employees that require daily filtering need a calendar entry per holiday.
		if (summaryOnly && shared != null)
			calendarLookup = SharedHolidays(dailyIds, shared);

		return new(employeeIds, dates, rowProjectionBuilder.BuildBatches(
			input,
			startDate,
			endDate,
			employees,
			attendanceByEmployeeDate,
			calendarLookup,
			captureModeLookup), summaries);
	}

	internal static IQueryable<EmployeeAttendance> Period(IQueryable<EmployeeAttendance> query, DateOnly startDate, DateOnly endDate) =>
		query.Where(x => x.AttendanceDate >= startDate && x.AttendanceDate <= endDate);

	internal static IQueryable<EmployeeAttendance> Daily(IQueryable<EmployeeAttendance> query, Guid[] dailyIds) =>
		query.Where(x => Enumerable.Contains(dailyIds, x.EmployeeId));

	internal static IQueryable<RegisterPunch> Punches(
		IQueryable<EmployeeAttendance> query, bool summaryOnly, bool searchRemarks, bool report) =>
		// Compact groups need punch presence and status, not full payroll, audit and shift evidence.
		// Detail views still need the punch evidence for timing and editability.
		query.Select(row => new RegisterPunch(
			row.EmployeeId, row.AttendanceDate, row.LastModificationTime ?? row.CreationTime,
			row.StatusType, row.EducationMediumStageId,
			report ? row.ResolvedPunchInUtc ?? row.TimeIn : row.TimeIn,
			report ? row.ResolvedPunchOutUtc ?? row.TimeOut : row.TimeOut,
			!summaryOnly || searchRemarks ? row.Remarks : null, row.HolidayWorkReason != null, summaryOnly || report ? null : row));

	private async Task<Dictionary<(Guid EmployeeId, DateOnly Date), RegisterPunch>> LoadLatestPunchesAsync(
		IQueryable<EmployeeAttendance> query, bool summaryOnly, bool searchRemarks, bool report)
	{
		var punches = await asyncExecuter.ToListAsync(Punches(query, summaryOnly, searchRemarks, report));
		var latest = new Dictionary<(Guid, DateOnly), RegisterPunch>(punches.Count);
		foreach (var punch in punches)
		{
			var key = (punch.EmployeeId, punch.AttendanceDate);
			if (!latest.TryGetValue(key, out var current) || punch.Updated > current.Updated)
				latest[key] = punch;
		}
		return latest;
	}

	private static bool IsIncomplete(RegisterPunch row) =>
		row.StatusType == EmployeeAttendanceStatusType.Present && (!row.TimeIn.HasValue || !row.TimeOut.HasValue);

	private Task<Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceCaptureMode>> ResolveMissingPunchCaptureModesAsync(
		IEnumerable<RegisterPunch> attendance)
	{
		var candidates = attendance.Where(IsIncomplete).ToList();
		if (candidates.Count == 0) return Task.FromResult(new Dictionary<(Guid, DateOnly), AttendanceCaptureMode>());
		return captureModes.Value.ResolveForDatesAsync(
			candidates.Select(row => row.EmployeeId), candidates.Select(row => row.AttendanceDate));
	}
}

internal sealed record RegisterBatches(List<Guid> EmployeeIds, List<DateOnly> Dates, IEnumerable<List<RegisterProjection>> Rows,
	RegisterSummaries? Summaries = null, Dictionary<Guid, string>? YearStageNames = null);

internal sealed record RegisterPunch(Guid EmployeeId, DateOnly AttendanceDate, DateTime Updated,
	EmployeeAttendanceStatusType StatusType, Guid? EducationMediumStageId, DateTimeOffset? TimeIn, DateTimeOffset? TimeOut,
	string? Remarks, bool WorkedOnHoliday, EmployeeAttendance? Details);
