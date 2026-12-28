using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

[RemoteService(false)]
public class TakeAttendanceSaveWorkflow(
	IEmployeeLeaveRepository employeeLeaveRepository,
	IEmployeeAttendanceRepository employeeAttendanceRepository,
	TakeAttendanceAccessService accessService,
	TakeAttendanceEmployeeStageResolver employeeStageResolver,
	TakeAttendanceEntryWriter entryWriter,
	TakeAttendanceTeacherAvailabilitySyncService teacherAvailabilitySyncService,
	TakeAttendancePayrollSnapshotInvalidator payrollSnapshotInvalidator,
	AttendancePayrollWriteGuard payrollWriteGuard,
	AttendanceLatePenaltyReconciler latePenalties,
	HrAuditWriter audit,
	IEmployeeShiftWriteFence shiftFence
	)
	: ApplicationService, ITransientDependency
{
	public async Task<TakeAttendanceSaveOutput> SaveDayAsync(TakeAttendanceSaveInput input)
	{
		if (input.Entries == null || input.Entries.Count == 0)
			throw new BusinessException(HRErrorCodes.TakeAttendanceEmptyEntries);
		var date = DateOnly.FromDateTime(TakeAttendanceDateParser.ParseNonFutureDate(input.AttendanceDate, Clock.Now));
		var prepared = await PrepareWritesAsync(input.Entries.Select(entry => (date, TakeAttendanceSaveEntryParser.Parse(entry))).ToList());
		await ApplyWritesAsync(prepared, input.SelfEditReason, manualSave: true);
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
			await EnsureRequestedEmployeesAreInScopeAsync(group.Select(item => item.Entry.EmployeeId).ToList(), group.Key, scope, stages);
		}
		await payrollWriteGuard.EnsureEditableAsync(targets, entries.Where(item => item.Entry.HolidayWorkReason != null)
			.Select(item => (item.Entry.EmployeeId, item.Date)).ToHashSet());
		await shiftFence.LockManyAsync(employees);
		stages = await employeeStageResolver.ResolveEmployeeStagesAsync(employees, scope);
		var existingQuery = await employeeAttendanceRepository.GetQueryableAsync();
		var prepared = new List<PreparedTakeAttendanceEntry>();
		var history = employees.ToDictionary(id => id, _ => new List<AttendancePolicyEvaluationPunchContext>());
		foreach (var group in datedEntries)
		{
			var date = group.Key;
			var staff = group.Select(item => item.Entry.EmployeeId).ToList();
			using var batch = await entryWriter.LoadLockedDayAsync(staff, date);
			var existing = (await AsyncExecuter.ToListAsync(existingQuery.Where(row => row.AttendanceDate == date && staff.Contains(row.EmployeeId))))
				.ToDictionary(row => row.EmployeeId);
			var approved = (await employeeLeaveRepository.GetApprovedAttendanceLeaveRowsForDateAsync(staff, date)).ToLookup(leave => leave.EmployeeId);
			foreach (var item in group)
			{
				var employeeId = item.Entry.EmployeeId;
				var previous = existing.GetValueOrDefault(employeeId);
				var accepted = await entryWriter.PrepareAsync(item.Entry with { MonthContext = history[employeeId] }, date, scope, stages,
					previous, approved[employeeId].ToList(), batch: batch);
				prepared.Add(accepted);
				if (!accepted.MetadataOnly)
					history[employeeId].Add(AttendancePolicyEvaluationPunchContext.From(accepted.Desired));
			}
		}
		return prepared;
	}

	internal async Task ApplyWritesAsync(IReadOnlyList<PreparedTakeAttendanceEntry> prepared, string? selfEditReason = null, bool manualSave = false)
	{
		var actor = CurrentUser.Id;
		bool IsOwnAttendance(PreparedTakeAttendanceEntry entry) => actor.HasValue && entry.Employee.UserId == actor;
		if (prepared.Any(IsOwnAttendance))
		{
			if (!manualSave) throw new BusinessException(HRErrorCodes.AttendanceSelfActionForbidden);
			selfEditReason = await accessService.RequireSelfEditReasonAsync(selfEditReason, 256);
		}
		var changed = new List<TakeAttendanceSavedEntry>();
		var punches = new List<AttendancePunchChange>();
		foreach (var entry in prepared)
		{
			var before = AttendancePunchChange.Capture(entry.Existing);
			var previous = IsOwnAttendance(entry) ? AuditValues(entry.Existing) : null;
			var holidayBefore = AuditValues(entry.Existing);
			var saved = await entryWriter.ApplyAsync(entry);
			if (previous != null)
			{
				var row = saved.Attendance;
				await audit.WriteAsync(null, "employee_attendance", row.Id, $"{row.EmployeeId}:{row.AttendanceDate:yyyy-MM-dd}",
					"adjusted", "School administrator recorded their own attendance.", selfEditReason,
					HrAuditWriter.Diff(previous, AuditValues(row)), new { row.EmployeeId, row.AttendanceDate });
			}
			if (entry.HolidayWorkReason != null)
				await audit.WriteAsync(null, "employee_attendance", saved.Attendance.Id,
					$"{saved.Attendance.EmployeeId}:{saved.Attendance.AttendanceDate:yyyy-MM-dd}", "adjusted",
					"Recorded attendance on a holiday.", entry.HolidayWorkReason,
					HrAuditWriter.Diff(holidayBefore, AuditValues(saved.Attendance)),
					new { saved.Attendance.EmployeeId, saved.Attendance.AttendanceDate });
			if (saved.AttendanceFactsChanged)
			{
				changed.Add(saved);
				punches.Add(new(saved.Attendance, before));
			}
		}
		await latePenalties.ReconcileAsync(punches, selfEditReason);
		await teacherAvailabilitySyncService.SyncBatchAsync(changed);

		if (UnitOfWorkManager.Current != null)
		{
			await UnitOfWorkManager.Current.SaveChangesAsync();
		}

		foreach (var group in changed.GroupBy(saved => saved.Attendance.AttendanceDate))
			await payrollSnapshotInvalidator.InvalidateAsync(group.Key, group.Select(saved => saved.Employee.Id).ToList());
	}

	private static object AuditValues(EmployeeAttendance? row) => new
	{
		Status = row?.StatusType, Arrival = row?.SchoolLocalTimeIn, Departure = row?.SchoolLocalTimeOut,
		WorkedOnHoliday = row?.HolidayWorkReason != null
	};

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
