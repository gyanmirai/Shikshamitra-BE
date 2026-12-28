using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Services;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

/// <summary>
/// Unpaid leave takes back the pay for a day that is already marked as worked.
/// Nobody should lose that pay by accident, so the person approving must confirm those dates first.
/// </summary>
public class LeaveWorkedDayGuard(
	IRepository<EmployeeAttendance, Guid> attendance,
	LeaveWorkCalendarUnitService workCalendar) : ITransientDependency
{
	public async Task EnsureConfirmedAsync(Guid employeeId, DateOnly start, DateOnly end, bool halfDay,
		LeavePaidType paidType, Guid academicYearId, IReadOnlyCollection<DateOnly>? confirmedDates)
	{
		if (paidType != LeavePaidType.Unpaid) return;
		using var tracking = attendance.DisableTracking();
		var marks = await attendance.GetListAsync(x => x.EmployeeId == employeeId && x.AttendanceDate >= start && x.AttendanceDate <= end &&
			(x.StatusType == EmployeeAttendanceStatusType.Present || x.StatusType == EmployeeAttendanceStatusType.HalfDayLeave));
		if (marks.Count == 0) return;

		var scheduled = await workCalendar.GetWorkingUnitsAsync(employeeId,
			start.ToDateTime(TimeOnly.MinValue), end.ToDateTime(TimeOnly.MinValue), academicYearId);
		// Working one half and taking the other half as leave loses nothing.
		var losesPay = marks.Where(mark => scheduled.TryGetValue(mark.AttendanceDate, out var unit) &&
				PayrollAttendanceCalculator.GetPayableUnitsForStatus(mark.StatusType, unit) >
				unit - LeaveWorkCalendarUnitService.GetLeaveUnits(unit, halfDay))
			.Select(mark => mark.AttendanceDate).Distinct().Order().ToArray();
		if (losesPay.Except(confirmedDates ?? []).Any())
			throw new BusinessException(HRErrorCodes.LeaveWorkedDaysConfirmationRequired).WithData("workedDates", losesPay);
	}
}
