using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

[RemoteService(false)]
public class TakeAttendanceSaveWorkflow(
	IStaffAttendanceDayLockRepository staffAttendanceDayLockRepository,
	IEmployeeLeaveRepository employeeLeaveRepository,
	IEmployeeAttendanceRepository employeeAttendanceRepository,
	TakeAttendanceAccessService accessService,
	TakeAttendanceHolidayReader holidayReader,
	TakeAttendanceEmployeeStageResolver employeeStageResolver,
	TakeAttendanceEntryWriter entryWriter,
	TakeAttendanceTeacherAvailabilitySyncService teacherAvailabilitySyncService,
	TakeAttendancePayrollSnapshotInvalidator payrollSnapshotInvalidator,
	AttendancePayrollWriteGuard payrollWriteGuard,
	IEmployeeShiftWriteFence shiftFence,
	HrAttendanceRolloutSettingsReader rolloutSettings
	)
	: ApplicationService, ITransientDependency
{
	public async Task<TakeAttendanceSaveOutput> SaveDayAsync(TakeAttendanceSaveInput input)
	{
		if (input.Entries == null || input.Entries.Count == 0)
			throw new BusinessException(HRErrorCodes.TakeAttendanceEmptyEntries);
		var date = DateOnly.FromDateTime(TakeAttendanceDateParser.ParseNonFutureDate(input.AttendanceDate, Clock.Now));
		var prepared = await PrepareWritesAsync(input.Entries.Select(entry => (date, TakeAttendanceSaveEntryParser.Parse(entry))).ToList());
		await ApplyWritesAsync(prepared);
		return new TakeAttendanceSaveOutput { UpsertedCount = prepared.Count };
	}

	internal async Task<List<PreparedTakeAttendanceEntry>> PrepareWritesAsync(
		IReadOnlyCollection<(DateOnly Date, ParsedTakeAttendanceEntry Entry)> entries)
	{
		var scope = await accessService.EnsureCanOperateAttendanceAsync();
		var datedEntries = entries.GroupBy(item => item.Date).OrderBy(group => group.Key).ToList();
		var targets = entries.Select(item => (item.Entry.EmployeeId, item.Date)).Distinct().ToList();
		if (targets.Count != entries.Count)
			throw new BusinessException(HRErrorCodes.AttendancePunchEditInvalid, "Submit each staff member only once per day.");
		var employees = targets.Select(item => item.EmployeeId).Distinct().OrderBy(id => id).ToList();
		var stages = await employeeStageResolver.ResolveEmployeeStagesAsync(employees, scope);
		foreach (var group in datedEntries)
		{
			TakeAttendanceDateParser.ParseNonFutureDate(group.Key.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Clock.Now);
			await EnsureDayEditableAsync(group.Key);
			await EnsureRequestedEmployeesAreInScopeAsync(group.Select(item => item.Entry.EmployeeId).ToList(), group.Key, scope, stages);
		}
		await payrollWriteGuard.EnsureEditableAsync(targets);
		foreach (var employeeId in employees)
			await shiftFence.LockAsync(employeeId);
		stages = await employeeStageResolver.ResolveEmployeeStagesAsync(employees, scope);
		var rollout = await rolloutSettings.ReadAsync();
		var existingQuery = await employeeAttendanceRepository.GetQueryableAsync();
		var prepared = new List<PreparedTakeAttendanceEntry>();
		var history = employees.ToDictionary(id => id, _ => new List<AttendancePolicyEvaluationPunchContext>());
		foreach (var group in datedEntries)
		{
			var date = group.Key;
			await EnsureDayEditableAsync(date);
			var staff = group.Select(item => item.Entry.EmployeeId).ToList();
			var existing = (await AsyncExecuter.ToListAsync(existingQuery.Where(row => row.AttendanceDate == date && staff.Contains(row.EmployeeId))))
				.ToDictionary(row => row.EmployeeId);
			var approved = (await employeeLeaveRepository.GetApprovedAttendanceLeaveRowsForDateAsync(staff, date)).ToLookup(leave => leave.EmployeeId);
			foreach (var item in group)
			{
				var employeeId = item.Entry.EmployeeId;
				var previous = existing.GetValueOrDefault(employeeId);
				var accepted = await entryWriter.PrepareAsync(item.Entry with { MonthContext = history[employeeId] }, date, scope, stages,
					previous, approved[employeeId].ToList(), rollout);
				prepared.Add(accepted);
				if (!accepted.MetadataOnly)
					history[employeeId].Add(AttendancePolicyEvaluationPunchContext.From(accepted.Desired));
			}
		}
		return prepared;
	}

	internal async Task ApplyWritesAsync(IReadOnlyList<PreparedTakeAttendanceEntry> prepared)
	{
		var changed = new List<TakeAttendanceSavedEntry>();
		foreach (var entry in prepared)
		{
			var saved = await entryWriter.ApplyAsync(entry);
			if (saved.AttendanceFactsChanged)
				changed.Add(saved);
		}
		foreach (var saved in changed)
			await teacherAvailabilitySyncService.SyncAsync(saved);

		if (UnitOfWorkManager.Current != null)
		{
			await UnitOfWorkManager.Current.SaveChangesAsync();
		}

		foreach (var group in changed.GroupBy(saved => saved.Attendance.AttendanceDate))
			await payrollSnapshotInvalidator.InvalidateAsync(group.Key, group.Select(saved => saved.Employee.Id).ToList());
	}

	private async Task EnsureDayEditableAsync(DateOnly date)
	{
		var holiday = await holidayReader.FindHolidayAsync(date);
		if (holiday != null)
			throw new BusinessException(HRErrorCodes.TakeAttendanceHolidayNotAllowed)
				.WithData("attendanceDate", date).WithData("holidayName", holiday.HolidayName);
		if (await staffAttendanceDayLockRepository.FindAsync(date) != null)
			throw new BusinessException(HRErrorCodes.TakeAttendanceDayLocked);
	}

	private async Task EnsureRequestedEmployeesAreInScopeAsync(
		List<Guid> requestedEmployeeIds,
		DateOnly dateOnly,
		UserScopeContext scope,
		IReadOnlyDictionary<Guid, Guid?> employeeStageMap)
	{
		var existingAttendanceStageByEmployeeId = await LoadExistingAttendanceStagesAsync(requestedEmployeeIds, dateOnly);
		foreach (var employeeId in requestedEmployeeIds)
		{
			employeeStageMap.TryGetValue(employeeId, out var assignmentStageId);
			existingAttendanceStageByEmployeeId.TryGetValue(employeeId, out var existingStageId);

			var resolvedStageId = assignmentStageId ?? existingStageId;
			await accessService.EnsureEmployeeScopeAllowedAsync(scope, resolvedStageId);
		}
	}

	private async Task<Dictionary<Guid, Guid?>> LoadExistingAttendanceStagesAsync(
		List<Guid> requestedEmployeeIds,
		DateOnly dateOnly)
	{
		var attendanceQuery = await employeeAttendanceRepository.GetQueryableAsync();
		var existingRows = await AsyncExecuter.ToListAsync(
			attendanceQuery
				.Where(x =>
					requestedEmployeeIds.Contains(x.EmployeeId) &&
					x.AttendanceDate == dateOnly)
				.Select(x => new
				{
					x.EmployeeId,
					x.EducationMediumStageId
				}));

		if (existingRows.Count == 0)
		{
			return new Dictionary<Guid, Guid?>();
		}

		return existingRows
			.GroupBy(x => x.EmployeeId)
			.ToDictionary(
				x => x.Key,
				x => x.Select(y => y.EducationMediumStageId).FirstOrDefault());
	}
}
