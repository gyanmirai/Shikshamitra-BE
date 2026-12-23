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
		bool includeWeeklyOffs = false)
	{
		var employees = await BuildFilteredEmployeesAsync(input, startDate, endDate, scope);
		if (selectedEmployeeIds != null) { var selected = selectedEmployeeIds.ToHashSet(); employees = employees.Where(x => selected.Contains(x.EmployeeId)).ToList(); }
		if (employees.Count == 0)
		{
			return new([], [], []);
		}

		var summaryOnly = input is GetGroupedAttendanceRegisterInput { IncludeDays: false };
		// Summary and lock counts only read attendance. Keep those entities out of the unit-of-work change scans.
		using var tracking = summaryOnly ? employeeAttendanceRepository.DisableTracking() : null;
		var employeeIds = employees.Select(x => x.EmployeeId).ToList();
		var attendanceQuery = await employeeAttendanceRepository.GetQueryableAsync();

		attendanceQuery = attendanceQuery.Where(x =>
			employeeIds.Contains(x.EmployeeId) &&
			x.AttendanceDate >= startDate &&
			x.AttendanceDate <= endDate);

		var attendanceRows = await asyncExecuter.ToListAsync(attendanceQuery);
		var attendanceByEmployeeDate = attendanceRows
			.GroupBy(x => (x.EmployeeId, x.AttendanceDate))
			.ToDictionary(x => x.Key, x => x.OrderByDescending(y => y.LastModificationTime ?? y.CreationTime).First());
		var dates = Enumerable.Range(0, endDate.DayNumber - startDate.DayNumber + 1)
			.Select(offset => startDate.AddDays(offset))
			.ToList();
		var calendarLookup = await lookupReader.BuildEmployeeCalendarLookupAsync(employeeIds, dates, includeWeeklyOffs, holidaysOnly: summaryOnly);
		var captureModeLookup = summaryOnly
			? await ResolveMissingPunchCaptureModesAsync(attendanceByEmployeeDate.Values)
			: await captureModeLookupResolver.ResolveForDatesOrDefaultAsync(employeeIds, dates);

		return new(employeeIds, dates, rowProjectionBuilder.BuildBatches(
			input,
			startDate,
			endDate,
			employees,
			attendanceByEmployeeDate,
			calendarLookup,
			captureModeLookup));
	}

	private Task<Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceCaptureMode>> ResolveMissingPunchCaptureModesAsync(
		IEnumerable<EmployeeAttendance> attendance)
	{
		var candidates = attendance.Where(row => row.StatusType == EmployeeAttendanceStatusType.Present &&
			(!row.TimeIn.HasValue || !row.TimeOut.HasValue)).ToList();
		return captureModeLookupResolver.ResolveForDatesOrDefaultAsync(
			candidates.Select(row => row.EmployeeId), candidates.Select(row => row.AttendanceDate));
	}
}

internal sealed record RegisterBatches(List<Guid> EmployeeIds, List<DateOnly> Dates, IEnumerable<List<RegisterProjection>> Rows);
