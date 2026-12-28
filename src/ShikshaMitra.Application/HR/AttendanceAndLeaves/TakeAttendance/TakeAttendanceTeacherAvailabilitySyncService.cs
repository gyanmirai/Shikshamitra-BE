using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

[RemoteService(false)]
public class TakeAttendanceTeacherAvailabilitySyncService(IRepository<TeacherAvailability, Guid> availabilityRepository)
	: ApplicationService, ITransientDependency
{
	[UnitOfWork]
	public virtual async Task SyncDateRangeAsync(DateTime fromDate, DateTime toDate)
	{
		var from = DateOnly.FromDateTime(fromDate.Date);
		var to = DateOnly.FromDateTime(toDate.Date);
		var attendanceRepository = LazyServiceProvider.LazyGetRequiredService<IEmployeeAttendanceRepository>();
		var attendanceQuery = await attendanceRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(
			attendanceQuery.Where(x => x.AttendanceDate >= from && x.AttendanceDate <= to));

		if (rows.Count == 0)
		{
			return;
		}

		var employeeIds = rows.Select(row => row.EmployeeId).Distinct().ToList();
		var employeeRepository = LazyServiceProvider.LazyGetRequiredService<IRepository<Employee, Guid>>();
		var employees = await employeeRepository.GetListAsync(x => employeeIds.Contains(x.Id));
		var employeeById = employees.ToDictionary(x => x.Id);

		foreach (var row in rows)
		{
			if (employeeById.TryGetValue(row.EmployeeId, out var employee))
			{
				await SyncAsync(new TakeAttendanceSavedEntry(employee, row));
			}
		}
	}

	[UnitOfWork]
	public virtual Task SyncAsync(TakeAttendanceSavedEntry savedEntry) => SyncBatchAsync([savedEntry], autoSave: true);

	// The save workflow has already validated unique employee/date pairs and flushes the unit of work once.
	internal async Task SyncBatchAsync(IReadOnlyList<TakeAttendanceSavedEntry> entries, bool autoSave = false)
	{
		var tenantId = CurrentTenant.Id;
		foreach (var group in entries.GroupBy(entry => entry.Attendance.AttendanceDate))
		{
			var date = group.Key;
			var availabilityDate = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			var teacherIds = group.Select(entry => entry.Attendance.EmployeeId).ToList();
			var active = (await availabilityRepository.GetListAsync(x =>
				x.TenantId == tenantId && x.TeacherId.HasValue && teacherIds.Contains(x.TeacherId.Value) &&
				x.AvailabilityDate == availabilityDate && !x.IsCancelled && x.SourceType == TeacherAvailabilitySource.Attendance))
				.ToLookup(x => x.TeacherId);
			var shifts = new Lazy<Task<Dictionary<Guid, EmployeeWorkShift>>>(async () =>
			{
				var windowResolver = LazyServiceProvider.LazyGetRequiredService<AttendanceAvailabilityWindowResolver>();
				return (await windowResolver.LoadShiftsAsync(group.Select(entry => entry.Employee), date, date))
					.ToDictionary(shift => shift.EmployeeId, EmployeeShiftResolver.Snapshot);
			});
			var year = new Lazy<Task<Guid?>>(() => ResolveYearAsync(availabilityDate));
			foreach (var entry in group)
			{
				var rows = active[entry.Attendance.EmployeeId]
					.Where(x => x.SourceEntityId == entry.Attendance.Id || !x.SourceEntityId.HasValue).ToList();
				await SyncEntryAsync(entry, availabilityDate, rows, shifts, year, autoSave);
			}
		}
	}

	private async Task<Guid?> ResolveYearAsync(DateTime availabilityDate)
	{
		var academicYearRepository = LazyServiceProvider.LazyGetRequiredService<IRepository<AcademicYear, Guid>>();
		var years = await academicYearRepository.GetQueryableAsync();
		return await AsyncExecuter.FirstOrDefaultAsync(years
			.Where(year => year.StartDate.Date <= availabilityDate.Date && year.EndDate.Date >= availabilityDate.Date)
			.OrderByDescending(year => year.StartDate)
			.Select(year => (Guid?) year.Id));
	}

	private async Task SyncEntryAsync(TakeAttendanceSavedEntry savedEntry, DateTime availabilityDate,
		List<TeacherAvailability> activeAttendanceRows, Lazy<Task<Dictionary<Guid, EmployeeWorkShift>>> shifts,
		Lazy<Task<Guid?>> year, bool autoSave)
	{
		var attendance = savedEntry.Attendance;
		var employee = savedEntry.Employee;
		var recorded = AttendancePunchEditProtection.HasAcceptedHalfDayContext(attendance);
		if (recorded && (attendance.AcceptedHalfDayOutcome != ApprovedHalfDayAttendanceOutcome.ConfirmedAbsent ||
			!attendance.AcceptedExpectedWorkStart.HasValue || !attendance.AcceptedExpectedWorkEnd.HasValue ||
			attendance.AcceptedExpectedWorkEnd <= attendance.AcceptedExpectedWorkStart) ||
		    !recorded && attendance.StatusType == EmployeeAttendanceStatusType.Present)
		{
			foreach (var row in activeAttendanceRows)
			{
				row.Cancel();
				await availabilityRepository.UpdateAsync(row, autoSave: false);
			}

			return;
		}

		var isFullDay = !recorded && attendance.StatusType == EmployeeAttendanceStatusType.FullDayLeave;
		var window = recorded
			? (Start: attendance.AcceptedExpectedWorkStart!.Value, End: attendance.AcceptedExpectedWorkEnd!.Value)
			: AttendanceAvailabilityWindowResolver.Resolve(
				(await shifts.Value).GetValueOrDefault(employee.Id), isFullDay, new TimeOnly(9, 0),
				isFullDay ? new TimeOnly(14, 15) : new TimeOnly(12, 0));
		var startTime = window.Start.ToString("HH:mm");
		var endTime = window.End.ToString("HH:mm");
		var reason = recorded ? "Marked absent during expected half-day work hours in HR attendance." : isFullDay
			? "Marked absent in HR attendance."
			: "Marked half-day unavailable in HR attendance.";

		var equivalent = activeAttendanceRows
			.Where(x => (recorded
				? x.SourceEntityId == attendance.Id && x.AttendanceWindowBasis == TeacherAvailability.RecordedAttendanceWindowBasis &&
				  x.StartTime == window.Start && x.EndTime == window.End
				: x.AttendanceWindowBasis == null && x.StartTime.ToString("HH:mm") == startTime && x.EndTime.ToString("HH:mm") == endTime) &&
			x.IsFullDay == isFullDay &&
			x.AvailabilityStatus == TeacherAvailabilityStatus.Unavailable)
			.OrderBy(x => x.CreationTime).ThenBy(x => x.Id).FirstOrDefault();

		if (equivalent is not null && !recorded && !savedEntry.HadAcceptedHalfDay &&
			activeAttendanceRows.All(row => row.AttendanceWindowBasis is null))
		{
			return;
		}

		foreach (var row in activeAttendanceRows)
		{
			if (equivalent?.Id == row.Id) continue;
			row.Cancel();
			await availabilityRepository.UpdateAsync(row, autoSave: false);
		}
		if (equivalent is not null) return;

		// This is a derived attendance fact, inside the already authorized/scoped
		// save workflow. It must not invoke the administrator-only manual API.
		// Other sources may overlap; only attendance-owned records are replaced.
		var academicYearId = await year.Value;
		var availability = new TeacherAvailability(
			GuidGenerator.Create(), CurrentTenant.Id,
			string.IsNullOrWhiteSpace(employee.EmployeeName) ? employee.EmployeeCode : employee.EmployeeName,
			availabilityDate, window.Start, window.End,
			TeacherAvailabilityStatus.Unavailable, TeacherAvailabilitySource.Attendance,
			reason, isFullDay, true, academicYearId, employee.Id,
			employee.Department ?? "Academic", attendance.Id, remarks: attendance.Remarks);
		if (recorded) availability.MarkRecordedAttendanceWindow();
		await availabilityRepository.InsertAsync(availability, autoSave: autoSave);
	}
}
