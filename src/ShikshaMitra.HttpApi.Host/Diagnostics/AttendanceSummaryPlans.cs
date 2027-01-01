using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;

namespace ShikshaMitra.Diagnostics;

public static class AttendanceSummaryPlans
{
	public static async Task PrepareAsync(ShikshaMitraDbContext db, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		// Match the explicit repository operators in the EF query cache key.
		// The marks reader disables tracking. Preparation never asks for a row.
		await AttendanceRegisterReadPlans.PrepareAsync(
			db.Set<Employee>().AsTracking(), db.Set<EmployeeOrganizationAssignment>().AsTracking(),
			db.Set<EmployeeAttendance>().AsNoTracking(), db.Set<SalarySlip>().AsTracking(),
			db.Set<PayrollRunItemSnapshot>().AsTracking(), db.Set<StaffAttendanceDayLock>().AsTracking(), token);
		var date = DateOnly.FromDateTime(DateTime.UnixEpoch);
		await EfCoreAttendanceSummaryCalendarReader.PreparePlansAsync(db, date, date, Guid.Empty, [Guid.Empty], token);
		await EfCoreAttendanceRegisterPolicyReader.PreparePlanAsync(db, Guid.Empty, date, date, token);
	}
}
