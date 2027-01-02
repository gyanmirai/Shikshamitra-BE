using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public static class AttendanceRegisterReadPlans
{
	// Translate the common projections using placeholders. The live reader always builds
	// its own authorized query, including any additional stage, search or status clauses.
	public static async Task PrepareAsync(IQueryable<Employee> employees, IQueryable<EmployeeOrganizationAssignment> assignments,
		IQueryable<EmployeeAttendance> marks, IQueryable<SalarySlip> slips, IQueryable<PayrollRunItemSnapshot> snapshots,
		IQueryable<StaffAttendanceDayLock> dayLocks, CancellationToken token)
	{
		var first = DateOnly.FromDateTime(DateTime.UnixEpoch);
		var options = new HrEmployeeScopeOptions { ActiveOnOrAfter = first, JoinedOnOrBefore = first };
		var roster = HrEmployeeScopedQueryBuilder.ApplyLifecycleFilter(employees, options);
		await AttendanceSummaryRead.PrepareAsync(AttendanceRegisterRowReader.ProjectEmployees(roster), token);
		await AttendanceSummaryRead.PrepareAsync(HrEmployeeScopeQueryService.StageRows(assignments, [Guid.Empty]), token);
		var period = AttendanceRegisterRowReader.Period(marks, first, first);
		await AttendanceSummaryRead.PrepareAsync(AttendanceRegisterRowReader.Counts(
			period, [Guid.Empty], first, AttendanceCaptureMode.Integrated), token);
		await AttendanceSummaryRead.PrepareAsync(AttendanceRegisterRowReader.Punches(
			AttendanceRegisterRowReader.Daily(period, [Guid.Empty]), summaryOnly: true, searchRemarks: false, report: false), token);
		await AttendanceSummaryRead.PrepareAsync(AttendanceLockReader.LockRows(slips, snapshots, dayLocks, [Guid.Empty],
			[AttendanceRegisterProjection.ToMonthYear(first)], [first], firstDayOnly: false), token);
		await AttendanceSummaryRead.PrepareAsync(AttendanceRegisterRowReader.ProjectEmployees(
			AttendanceRegisterRowReader.ForEmployee(roster, Guid.Empty)), token);
		await AttendanceSummaryRead.PrepareAsync(AttendanceRegisterRowReader.Punches(
			AttendanceRegisterRowReader.Daily(period, [Guid.Empty]), summaryOnly: false, searchRemarks: false, report: false), token);
	}
}
