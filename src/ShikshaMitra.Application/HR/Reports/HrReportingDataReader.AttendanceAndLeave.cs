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
	private async IAsyncEnumerable<Dictionary<string, object?>> ReadLeaveAsync(
		HrReportParametersDto p,
		Guid[] staffIds, Func<Guid, (string EmployeeCode, string EmployeeName, string? Department)> getStaffIdentity, Func<Task>? ensureActive)
	{
		var from = p.FromDate ?? throw HrReportingEngine.Invalid("Choose a date range."); var to = p.ToDate!.Value;
		var leaveQuery = (await leaveRepository.GetQueryableAsync()).Where(x => Enumerable.Contains(staffIds, x.EmployeeId) && x.EndDateOnly >= from && x.StartDateOnly <= to);
		if (await executor.CountAsync(leaveQuery) > HrReportingEngine.MaximumPopulation) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
		await foreach (var leaves in BatchesAsync(leaveQuery.OrderBy(x => x.Id), ensureActive))
		{
			foreach (var leave in leaves)
			{
				var employee = getStaffIdentity(leave.EmployeeId);
				var units = leave.ApprovedLeaveUnits;
				if (leave.Status == EmployeeLeaveStatusType.Approved && (leave.StartDateOnly < from || leave.EndDateOnly > to))
					units = Math.Min(units, await Service<LeaveWorkCalendarUnitService>().CalculateUnitsAsync(leave.EmployeeId, (leave.StartDateOnly < from ? from : leave.StartDateOnly).ToDateTime(TimeOnly.MinValue), (leave.EndDateOnly > to ? to : leave.EndDateOnly).ToDateTime(TimeOnly.MinValue), leave.HalfDay, p.AcademicYearId));
				yield return new()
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
				};
			}
		}
	}

	internal async IAsyncEnumerable<List<Dictionary<string, object?>>> AttendanceBatchesAsync(
		HrReportParametersDto p, UserScopeContext scope, DateTimeOffset now, string timezone, Func<Task>? ensureActive)
	{
		var from = p.FromDate ?? throw HrReportingEngine.Invalid("Choose a date range.");
		var to = p.ToDate!.Value;
		var employees = await EmployeesAsync("attendance", p, scope);
		var limit = HrReportingEngine.MaximumPopulation / (to.DayNumber - from.DayNumber + 1);
		var staffIds = (await executor.ToListAsync(employees.Select(e => e.Id).Take(limit + 1))).ToArray();
		if (staffIds.Length > limit) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
		if (staffIds.Length == 0) yield break;

		using var tracking = leaveRepository.DisableTracking();
		var leaves = (await leaveRepository.GetQueryableAsync()).Where(x => Enumerable.Contains(staffIds, x.EmployeeId)
			&& x.EndDateOnly >= from && x.StartDateOnly <= to);
		if (await executor.CountAsync(leaves) > HrReportingEngine.MaximumPopulation) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
		var approved = (await executor.ToListAsync(leaves.Where(x => x.Status == EmployeeLeaveStatusType.Approved)
			.Select(x => new { x.EmployeeId, x.StartDateOnly, x.EndDateOnly, x.HalfDay }))).ToLookup(x => x.EmployeeId);
		var assignments = (await Service<EmployeeShiftResolver>().LoadAsync(staffIds, from, to)).ToLookup(a => a.EmployeeId);
		var input = new GetAttendanceRegisterInput { AcademicYearId = p.AcademicYearId, EducationMediumStageId = p.EducationMediumStageId };
		await foreach (var register in Service<AttendanceRegisterRowReader>().ReportBatchesAsync(input, from, to, scope, staffIds, ensureActive))
		{
			yield return register.Select(x =>
			{
				var shift = assignments[x.EmployeeId].SingleOrDefault(a => a.Covers(x.AttendanceDate));
				var dayState = HrReportingAttendanceDay.State(x.AttendanceDate, now, timezone, shift?.StartTime, shift?.EndTime);
				var isLeave = false;
				var leaveClassification = "Half-day approved leave";
				foreach (var leave in approved[x.EmployeeId])
				{
					if (leave.StartDateOnly > x.AttendanceDate || leave.EndDateOnly < x.AttendanceDate) continue;
					isLeave = true;
					if (leave.HalfDay) continue;
					leaveClassification = "Approved leave";
					break;
				}
				var classification = x.IsHoliday ? x.WorkedOnHoliday ? "Worked on holiday" : x.HolidayName == "Weekly off" ? "Non-working day" : "Holiday" : isLeave ? leaveClassification : dayState == "Future" ? "Future" : x.Status == AttendanceRegisterStatus.NotMarked ? dayState == "Open" ? "Open day" : "Not recorded" : x.Status.ToString();
				var exception = x.IsHoliday || isLeave || dayState != "Closed" ? "" : !x.IsMarked ? "Not recorded" : IsMissingPunch(x) ? "Missing punch" : "";
				var punchIssue = exception != "Missing punch" ? "" : !x.TimeIn.HasValue && !x.TimeOut.HasValue ? "Missing both punches" : !x.TimeIn.HasValue ? "Missing in-punch" : "Missing out-punch";
				return new Dictionary<string, object?>(16)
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
}
