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
	HrEmployeeScopeQueryService hrEmployeeScopeQueryService,
	AttendanceRegisterLookupReader lookupReader,
	AttendanceCaptureModeLookupResolver captureModeLookupResolver,
	AttendanceRegisterRowProjectionBuilder rowProjectionBuilder,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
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
		var employees = await BuildFilteredEmployeesAsync(input, startDate, endDate, scope);
		if (selectedEmployeeIds != null) { var selected = selectedEmployeeIds.ToHashSet(); employees = employees.Where(x => selected.Contains(x.EmployeeId)).ToList(); }
		return await LoadEmployeesAsync(input, startDate, endDate, employees, includeWeeklyOffs, aggregate);
	}

	internal async IAsyncEnumerable<List<RegisterProjection>> ReportBatchesAsync(
		GetAttendanceRegisterInput input, DateOnly startDate, DateOnly endDate, UserScopeContext scope,
		Guid[] staffIds, Func<Task>? ensureActive)
	{
		var selected = staffIds.ToHashSet();
		var employees = await BuildFilteredEmployeesAsync(input, startDate, endDate, scope);
		// Keep staff together in register order and release each window's calendar and punches before the next.
		var size = Math.Max(1, 2000 / (endDate.DayNumber - startDate.DayNumber + 1));
		foreach (var staff in employees.Where(e => selected.Contains(e.EmployeeId)).Chunk(500))
		{
			using var report = await lookupReader.OpenReportCalendarAsync(staff.Select(e => e.EmployeeId).ToArray(), startDate, endDate);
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
		// Summary and lock counts only read attendance. Keep those entities out of the unit-of-work change scans.
		using var tracking = summaryOnly || report != null ? employeeAttendanceRepository.DisableTracking() : null;
		var employeeIds = employees.Select(x => x.EmployeeId).ToList();
		var attendanceQuery = (await employeeAttendanceRepository.GetQueryableAsync())
			.Where(x => x.AttendanceDate >= startDate && x.AttendanceDate <= endDate);
		var dates = Enumerable.Range(0, endDate.DayNumber - startDate.DayNumber + 1)
			.Select(offset => startDate.AddDays(offset))
			.ToList();
		var calendarLookup = await lookupReader.BuildEmployeeCalendarLookupAsync(employeeIds, dates, includeWeeklyOffs, holidaysOnly: summaryOnly, report: report);
		RegisterSummaries? summaries = null;
		if (aggregate && summaryOnly && input.Status is null && input.PayrollState == AttendanceRegisterPayrollState.All)
		{
			// A partial employment period or a remark-only match needs the existing day filter.
			var search = input.Search?.Trim();
			var wholePeriod = employees.Where(e => IsEmployeeEligibleOnDate(e, startDate) && IsEmployeeEligibleOnDate(e, endDate)
				&& (string.IsNullOrEmpty(search) || MatchesSearch(e, search))).ToDictionary(e => e.EmployeeId);
			if (wholePeriod.Count > 0)
			{
				summaries = await LoadSummariesAsync(attendanceQuery, wholePeriod, dates, calendarLookup);
				employees = employees.Where(e => !wholePeriod.ContainsKey(e.EmployeeId)).ToList();
				if (employees.Count == 0) return new(employeeIds, dates, [], summaries);
			}
		}

		var dailyIds = employees.Select(x => x.EmployeeId).ToArray();
		var attendanceByEmployeeDate = await LoadLatestPunchesAsync(
			attendanceQuery.Where(x => Enumerable.Contains(dailyIds, x.EmployeeId)), summaryOnly, !string.IsNullOrWhiteSpace(input.Search), report != null);
		// Reports only consult capture mode to classify incomplete present marks.
		var captureModeLookup = summaryOnly || report != null
			? await ResolveMissingPunchCaptureModesAsync(attendanceByEmployeeDate.Values)
			: await captureModeLookupResolver.ResolveForDatesOrDefaultAsync(employeeIds, dates);

		return new(employeeIds, dates, rowProjectionBuilder.BuildBatches(
			input,
			startDate,
			endDate,
			employees,
			attendanceByEmployeeDate,
			calendarLookup,
			captureModeLookup), summaries);
	}

	private async Task<Dictionary<(Guid EmployeeId, DateOnly Date), RegisterPunch>> LoadLatestPunchesAsync(
		IQueryable<EmployeeAttendance> query, bool summaryOnly, bool searchRemarks, bool report)
	{
		// Compact groups need punch presence and status, not full payroll, audit and shift evidence.
		// Detail and correction paths keep the original entity for timing and writes.
		var punches = await asyncExecuter.ToListAsync(query.Select(row => new RegisterPunch(
			row.EmployeeId, row.AttendanceDate, row.LastModificationTime ?? row.CreationTime,
			row.StatusType, row.EducationMediumStageId,
			report ? row.ResolvedPunchInUtc ?? row.TimeIn : row.TimeIn,
			report ? row.ResolvedPunchOutUtc ?? row.TimeOut : row.TimeOut,
			!summaryOnly || searchRemarks ? row.Remarks : null, row.HolidayWorkReason != null, summaryOnly || report ? null : row)));
		var latest = new Dictionary<(Guid, DateOnly), RegisterPunch>(punches.Count);
		foreach (var punch in punches)
		{
			var key = (punch.EmployeeId, punch.AttendanceDate);
			if (!latest.TryGetValue(key, out var current) || punch.Updated > current.Updated)
				latest[key] = punch;
		}
		return latest;
	}

	private Task<Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceCaptureMode>> ResolveMissingPunchCaptureModesAsync(
		IEnumerable<RegisterPunch> attendance)
	{
		var candidates = attendance.Where(row => row.StatusType == EmployeeAttendanceStatusType.Present &&
			(!row.TimeIn.HasValue || !row.TimeOut.HasValue)).ToList();
		return captureModeLookupResolver.ResolveForDatesOrDefaultAsync(
			candidates.Select(row => row.EmployeeId), candidates.Select(row => row.AttendanceDate));
	}
}

internal sealed record RegisterBatches(List<Guid> EmployeeIds, List<DateOnly> Dates, IEnumerable<List<RegisterProjection>> Rows,
	RegisterSummaries? Summaries = null);

internal sealed record RegisterPunch(Guid EmployeeId, DateOnly AttendanceDate, DateTime Updated,
	EmployeeAttendanceStatusType StatusType, Guid? EducationMediumStageId, DateTimeOffset? TimeIn, DateTimeOffset? TimeOut,
	string? Remarks, bool WorkedOnHoliday, EmployeeAttendance? Details);
