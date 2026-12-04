using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegisterLockState;

namespace ShikshaMitra.HR.Reports;

public partial class HrReportingDataReader
{
	private async Task<List<Dictionary<string, object?>>> ReadAttendanceAndLeaveAsync(
		string dataset, HrReportParametersDto p, UserScopeContext scope, DateTimeOffset now, string timezone,
		Guid[] staffIds, Func<Guid, (string EmployeeCode, string EmployeeName, string? Department)> getStaffIdentity)
	{
		var from = p.FromDate ?? throw HrReportingEngine.Invalid("Choose a date range."); var to = p.ToDate!.Value;
		var leaveQuery = (await leaveRepository.GetQueryableAsync()).Where(x => Enumerable.Contains(staffIds, x.EmployeeId) && x.EndDateOnly >= from && x.StartDateOnly <= to);
		if (await executor.CountAsync(leaveQuery) > HrReportingEngine.MaximumPopulation) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
		var leaves = await executor.ToListAsync(leaveQuery);
		if (dataset == "leave")
		{
			var result = new List<Dictionary<string, object?>>();
			foreach (var leave in leaves)
			{
				var employee = getStaffIdentity(leave.EmployeeId);
				var units = leave.ApprovedLeaveUnits;
				if (leave.Status == EmployeeLeaveStatusType.Approved && (leave.StartDateOnly < from || leave.EndDateOnly > to))
					units = Math.Min(units, await leaveUnits.CalculateUnitsAsync(leave.EmployeeId, (leave.StartDateOnly < from ? from : leave.StartDateOnly).ToDateTime(TimeOnly.MinValue), (leave.EndDateOnly > to ? to : leave.EndDateOnly).ToDateTime(TimeOnly.MinValue), leave.HalfDay, p.AcademicYearId));
				result.Add(new()
				{
					["requestNo"] = leave.PublicId,
					["__employeeId"] = leave.EmployeeId,
					["employeeCode"] = employee.EmployeeCode,
					["employeeName"] = employee.EmployeeName,
					["department"] = employee.Department,
					["leaveType"] = (leave.ApprovedPaidType ?? leave.PaidType).ToString(),
					["startDate"] = leave.StartDateOnly,
					["endDate"] = leave.EndDateOnly,
					["status"] = leave.Status.ToString(),
					["approvedUnits"] = units,
					["description"] = leave.Description
				});
			}
			return result;
		}
		if ((long) staffIds.Length * (to.DayNumber - from.DayNumber + 1) > HrReportingEngine.MaximumPopulation) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
		var staffAssignments = await shiftResolver.LoadAsync(staffIds, from, to);
		var register = await attendanceReader.BuildRowsAsync(new GetAttendanceRegisterInput { AcademicYearId = p.AcademicYearId, EducationMediumStageId = p.EducationMediumStageId }, from, to, scope, staffIds, includeWeeklyOffs: true);
		var approved = leaves.Where(x => x.Status == EmployeeLeaveStatusType.Approved).ToLookup(x => x.EmployeeId);
		return register.Select(x =>
		{
			var shift = staffAssignments.SingleOrDefault(a => a.EmployeeId == x.EmployeeId && a.Covers(x.AttendanceDate));
			var dayState = HrReportingAttendanceDay.State(x.AttendanceDate, now, timezone, shift?.StartTime, shift?.EndTime);
			var dayLeaves = approved[x.EmployeeId].Where(l => l.StartDateOnly <= x.AttendanceDate && l.EndDateOnly >= x.AttendanceDate).ToList();
			var isLeave = dayLeaves.Any();
			var leaveClassification = dayLeaves.Any(l => !l.HalfDay) ? "Approved leave" : "Half-day approved leave";
			var classification = x.IsHoliday ? x.HolidayName == "Weekly off" ? "Non-working day" : "Holiday" : isLeave ? leaveClassification : dayState == "Future" ? "Future" : x.Status == AttendanceRegisterStatus.NotMarked ? dayState == "Open" ? "Open day" : "Not recorded" : x.Status.ToString();
			var exception = x.IsHoliday || isLeave || dayState != "Closed" ? "" : !x.IsMarked ? "Not recorded" : IsMissingPunch(x) ? "Missing punch" : "";
			var punchIssue = exception != "Missing punch" ? "" : !x.TimeIn.HasValue && !x.TimeOut.HasValue ? "Missing both punches" : !x.TimeIn.HasValue ? "Missing in-punch" : "Missing out-punch";
			return new Dictionary<string, object?>
			{
				["__employeeId"] = x.EmployeeId,
				["employeeId"] = x.EmployeeId.ToString(),
				["attendanceDate"] = x.AttendanceDate,
				["employeeCode"] = x.EmployeeCode,
				["employeeName"] = x.EmployeeName,
				["department"] = x.Department,
				["status"] = x.Status.ToString(),
				["classification"] = classification,
				["exception"] = exception,
				["timeIn"] = x.TimeIn,
				["timeOut"] = x.TimeOut,
				["hoursWorked"] = x.TimeIn.HasValue && x.TimeOut.HasValue ? (decimal?) (x.TimeOut.Value - x.TimeIn.Value).TotalHours : null,
				["periodState"] = dayState,
				["punchIssue"] = punchIssue,
				["remarks"] = x.Remarks,
				["holiday"] = x.HolidayName
			};
		}).ToList();
	}
}
