using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceAvailabilityWindowResolver(EmployeeShiftResolver shiftResolver)
	: DomainService
{
	public static readonly Expression<Func<TeacherAvailability, bool>> HasReadableWindow =
		row => row.SourceType != TeacherAvailabilitySource.Attendance || row.AttendanceWindowBasis == null ||
			(row.AttendanceWindowBasis == TeacherAvailability.RecordedAttendanceWindowBasis && row.SourceEntityId.HasValue &&
			 row.SourceEntityId != Guid.Empty && row.EndTime > row.StartTime);

	public static bool UsesRecordedWindow(TeacherAvailability row) =>
		row.SourceType == TeacherAvailabilitySource.Attendance && row.AttendanceWindowBasis.HasValue;

	public static (TimeOnly Start, TimeOnly End)? GetRecordedWindow(TeacherAvailability row) =>
		row.AttendanceWindowBasis == TeacherAvailability.RecordedAttendanceWindowBasis && row.SourceEntityId is Guid sourceId &&
		sourceId != Guid.Empty && row.EndTime > row.StartTime ? (row.StartTime, row.EndTime) : null;

	public async Task<(TimeOnly Start, TimeOnly End)> ResolveAsync(
		Employee employee,
		bool isFullDay,
		TimeOnly fallbackStart,
		TimeOnly fallbackEnd, DateOnly date)
	{
		var shift = await shiftResolver.FindShiftAsync(employee.Id, date);
		return Resolve(shift, isFullDay, fallbackStart, fallbackEnd);
	}

	public Task<List<EmployeeShiftAssignment>> LoadShiftsAsync(IEnumerable<IAttendanceEmployee> employees, DateOnly from, DateOnly to) =>
		shiftResolver.LoadAsync(employees.Select(x => x.Id), from, to);

	public static (TimeOnly Start, TimeOnly End) Resolve(
		EmployeeWorkShift? shift,
		bool isFullDay,
		TimeOnly fallbackStart,
		TimeOnly fallbackEnd)
	{

		if (shift == null || shift.EndTime <= shift.StartTime)
		{
			return (fallbackStart, fallbackEnd);
		}

		var end = isFullDay
			? shift.EndTime
			: shift.StartTime.Add((shift.EndTime - shift.StartTime) / 2);
		return (shift.StartTime, end);
	}
}
