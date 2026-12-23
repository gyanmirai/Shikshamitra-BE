using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees;
using Volo.Abp.DependencyInjection;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegisterProjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceRegisterRowProjectionBuilder : ITransientDependency
{
	internal IEnumerable<List<RegisterProjection>> BuildBatches(
		GetAttendanceRegisterInput input,
		DateOnly startDate,
		DateOnly endDate,
		List<EmployeeProjection> employees,
		Dictionary<(Guid EmployeeId, DateOnly Date), RegisterPunch> attendanceByEmployeeDate,
		Dictionary<(Guid EmployeeId, DateOnly Date), RegisterCalendarDay> calendarLookup,
		Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceCaptureMode> captureModeLookup)
	{
		var months = Enumerable.Range(0, endDate.DayNumber - startDate.DayNumber + 1)
			.Select(startDate.AddDays).ToDictionary(date => date, ToMonthYear);
		var search = input.Search?.Trim();
		foreach (var employee in employees)
		{
			var rows = new List<RegisterProjection>(months.Count);
			AddEmployeeRows(
				rows,
				months,
				input,
				startDate,
				endDate,
				employee,
				attendanceByEmployeeDate,
				calendarLookup,
				captureModeLookup,
				string.IsNullOrEmpty(search) || MatchesSearch(employee, search) ? null : search);
			if (rows.Count != 0) yield return rows;
		}
	}

	private static void AddEmployeeRows(
		List<RegisterProjection> rows,
		Dictionary<DateOnly, string> months,
		GetAttendanceRegisterInput input,
		DateOnly startDate,
		DateOnly endDate,
		EmployeeProjection employee,
		Dictionary<(Guid EmployeeId, DateOnly Date), RegisterPunch> attendanceByEmployeeDate,
		Dictionary<(Guid EmployeeId, DateOnly Date), RegisterCalendarDay> calendarLookup,
		Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceCaptureMode> captureModeLookup,
		string? requiredRemark)
	{
		for (var day = startDate.DayNumber; day <= endDate.DayNumber; day++)
		{
			var date = DateOnly.FromDayNumber(day);
			if (!IsEmployeeEligibleOnDate(employee, date))
			{
				continue;
			}

			attendanceByEmployeeDate.TryGetValue((employee.EmployeeId, date), out var attendance);
			if (requiredRemark != null && attendance?.Remarks?.Contains(requiredRemark, StringComparison.OrdinalIgnoreCase) != true)
				continue;
			if (input.Status.HasValue && attendance?.StatusType != input.Status.Value)
			{
				continue;
			}

			calendarLookup.TryGetValue((employee.EmployeeId, date), out var calendar);
			var captureMode = captureModeLookup.GetValueOrDefault((employee.EmployeeId, date), AttendanceCaptureMode.Integrated);
			rows.Add(BuildRow(employee, date, months[date], attendance, calendar, captureMode));
		}
	}

	private static RegisterProjection BuildRow(
		EmployeeProjection employee,
		DateOnly date,
		string payrollMonth,
		RegisterPunch? attendance,
		RegisterCalendarDay calendar,
		AttendanceCaptureMode captureMode) =>
		new()
		{
			Attendance = attendance?.Details,
			AttendanceId = attendance?.Details?.Id,
			EmployeeId = employee.EmployeeId,
			AttendanceDate = date,
			PayrollMonth = payrollMonth,
			Status = attendance == null
				? AttendanceRegisterStatus.NotMarked
				: MapRegisterStatus(attendance.StatusType),
			IsMarked = attendance != null,
			EducationMediumStageId = ResolveRegisterDisplayStage(attendance, employee),
			EmployeeName = employee.EmployeeName,
			EmployeeCode = employee.EmployeeCode,
			MobileNo = employee.MobileNo,
			Department = employee.Department,
			EmployeeGroup = employee.EmployeeGroup,
			RoleId = employee.RoleId,
			TimeIn = attendance?.TimeIn,
			TimeOut = attendance?.TimeOut,
			Remarks = attendance?.Remarks,
			CaptureMode = captureMode,
			Source = attendance?.Details?.Source ?? AttendanceRecordSource.Manual,
			Calendar = calendar,
			IsHoliday = calendar.Holiday != null,
			HolidayName = calendar.Holiday?.Name
		};

	private static Guid? ResolveRegisterDisplayStage(RegisterPunch? attendance, EmployeeProjection employee)
	{
		if (attendance?.EducationMediumStageId.HasValue == true &&
		    employee.AssignedStageIds.Contains(attendance.EducationMediumStageId.Value))
		{
			return attendance.EducationMediumStageId;
		}

		return employee.EducationMediumStageId;
	}
}
