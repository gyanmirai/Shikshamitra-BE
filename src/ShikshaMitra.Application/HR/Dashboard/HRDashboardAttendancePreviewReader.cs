using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Dashboard;

[RemoteService(false)]
public class HRDashboardAttendancePreviewReader(
	IEmployeeAttendanceRepository attendanceRepository,
	IEmployeeLeaveRepository leaveRepository,
	HRDashboardEmployeeScopeReader employeeScopeReader) : ApplicationService
{
	public async Task<HRDashboardAttendancePreviewDto> BuildAsync(DateOnly date, UserScopeContext scope)
	{
		var activeEmployeeIds = (await employeeScopeReader.GetScopedEmployeeQueryAsync(scope))
			.Where(e => e.EmployeeStatusType == EmployeeStatusType.Active)
			.Select(e => e.Id);
		var totalStaff = await AsyncExecuter.CountAsync(activeEmployeeIds);
		var attendanceQuery = await attendanceRepository.GetQueryableAsync();
		var leaveQuery = await leaveRepository.GetQueryableAsync();
		var trendStart = date.AddDays(-6);
		var trendEnd = date;
		var attendanceRows = await AsyncExecuter.ToListAsync(
			attendanceQuery.Where(a =>
				a.AttendanceDate >= trendStart &&
				a.AttendanceDate <= trendEnd &&
				activeEmployeeIds.Contains(a.EmployeeId))
				.Select(a => new AttendanceTrendRow(
					a.EmployeeId,
					a.AttendanceDate,
					a.StatusType)));
		var leaveTrendRows = await AsyncExecuter.ToListAsync(
			leaveQuery.Where(l =>
				l.Status == EmployeeLeaveStatusType.Approved &&
				l.StartDateOnly <= trendEnd &&
				l.EndDateOnly >= trendStart &&
				activeEmployeeIds.Contains(l.EmployeeId))
				.Select(l => new LeaveTrendRow(
					l.EmployeeId,
					l.StartDateOnly,
					l.EndDateOnly,
					l.HalfDay)));

		var attendanceToday = HRDashboardProjection.BuildAttendanceToday(
			attendanceRows,
			leaveTrendRows,
			trendEnd,
			totalStaff);
		var attendanceTrend = HRDashboardProjection.BuildAttendanceTrend(
			attendanceRows,
			leaveTrendRows,
			trendStart,
			trendEnd);
		var missing = attendanceToday.MissingAttendance;
		return new HRDashboardAttendancePreviewDto
		{
			Date = date.ToDateTime(TimeOnly.MinValue),
			TotalStaff = totalStaff,
			Present = attendanceToday.Present,
			Absent = attendanceToday.Absent,
			HalfDay = attendanceToday.HalfDay,
			MissingAttendance = missing,
			AttendanceRate = attendanceToday.AttendanceRate,
			Trend = attendanceTrend,
			ShiftSummary =
			[
				new HRDashboardShiftSummaryDto
				{
					ShiftName = "All Staff",
					StaffCount = totalStaff,
					Present = attendanceToday.Present,
					Missing = missing
				}
			]
		};
	}
}
