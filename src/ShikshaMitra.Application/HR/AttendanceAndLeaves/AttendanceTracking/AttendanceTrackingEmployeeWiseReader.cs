using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceTracking;
using ShikshaMitra.HR.Employees;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[RemoteService(false)]
public class AttendanceTrackingEmployeeWiseReader(
	IEmployeeAttendanceRepository attendanceRepository,
	IEmployeeLeaveRepository leaveRepository,
	IEmployeeRepository employeeRepository,
	AttendanceRegisterLookupReader calendarReader)
	: ApplicationService, ITransientDependency
{
	public async Task<AttendanceEmployeeWiseResponse> GetEmployeeWiseAsync(
		GetAttendanceEmployeeWiseInput input,
		IReadOnlyCollection<Guid> educationMediumStageIds,
		bool includeUnassigned = false)
	{
		var startDate = AttendanceTrackingFormatting.ParseDate(input.StartDate);
		var endDate = AttendanceTrackingFormatting.ParseDate(input.EndDate);

		if (endDate < startDate)
		{
			throw new BusinessException(HRErrorCodes.AttendanceEndDateBeforeStartDate);
		}

		const int maxDateRangeDays = 90;
		if ((endDate - startDate).Days > maxDateRangeDays)
		{
			throw new BusinessException(HRErrorCodes.AttendanceDateRangeTooLarge);
		}

		var startDateOnly = DateOnly.FromDateTime(startDate);
		var endDateOnly = DateOnly.FromDateTime(endDate);
		var employee = await employeeRepository.GetAsync(input.EmployeeId);
		var employmentStart = EmployeeLifecycleEligibility.GetEffectiveEmploymentStartDate(employee);

		var attendanceQuery = await attendanceRepository.GetQueryableAsync();
		var leaveQuery = await leaveRepository.GetQueryableAsync();

		var scopedAttendanceQuery = attendanceQuery
			.Where(a => a.EmployeeId == input.EmployeeId &&
			            a.AttendanceDate >= startDateOnly &&
			            a.AttendanceDate <= endDateOnly);
		if (educationMediumStageIds.Count > 0 || input.AcademicYearId.HasValue)
		{
			scopedAttendanceQuery = scopedAttendanceQuery.Where(a =>
				(includeUnassigned && !a.EducationMediumStageId.HasValue) ||
				(a.EducationMediumStageId.HasValue && educationMediumStageIds.Contains(a.EducationMediumStageId.Value)));
		}

		var attendanceRecords = await AsyncExecuter.ToListAsync(
			scopedAttendanceQuery.OrderBy(a => a.AttendanceDate));

		var leaves = await AsyncExecuter.ToListAsync(
			leaveQuery
				.Where(l =>
					l.EmployeeId == input.EmployeeId &&
					(l.Status == EmployeeLeaveStatusType.Rejected || l.Status == EmployeeLeaveStatusType.Approved) &&
					l.StartDateOnly <= endDateOnly && l.EndDateOnly >= startDateOnly));

		var items = new List<AttendanceEmployeeWiseItem>();
		var summary = new AttendanceSummary();
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Clock.Now.ToUniversalTime(),
			TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")));
		var dates = Enumerable.Range(0, (endDate - startDate).Days + 1).Select(i => startDateOnly.AddDays(i));
		var calendar = await calendarReader.BuildEmployeeCalendarLookupAsync([input.EmployeeId], dates);

		for (var date = startDate; date <= endDate; date = date.AddDays(1))
		{
			var dateOnly = DateOnly.FromDateTime(date);
			var attendance = attendanceRecords.FirstOrDefault(a => a.AttendanceDate == dateOnly);
			var hasRejectedLeave = leaves.Any(l => l.Status == EmployeeLeaveStatusType.Rejected &&
				l.StartDateOnly <= dateOnly && l.EndDateOnly >= dateOnly);
			var approvedLeaves = leaves.Where(l => l.Status == EmployeeLeaveStatusType.Approved &&
				l.StartDateOnly <= dateOnly && l.EndDateOnly >= dateOnly).ToList();
			var approvedUnits = Math.Min(1m, approvedLeaves.Sum(leave => leave.HalfDay ? 0.5m : 1m));
			var calendarDay = calendar.GetValueOrDefault((input.EmployeeId, dateOnly));
			var outsideEmployment = dateOnly < employmentStart ||
				(employee.StatusEffectiveDate.HasValue && dateOnly > employee.StatusEffectiveDate.Value);
			var dayOff = calendarDay.Holiday != null || calendarDay.IsWeeklyOff;
			var status = outsideEmployment ? AttendanceTrackingStatus.OutsideEmployment
				: calendarDay.Holiday != null ? AttendanceTrackingStatus.Holiday
				: calendarDay.IsWeeklyOff ? AttendanceTrackingStatus.WeeklyOff
				: approvedUnits == 1m ? AttendanceTrackingStatus.ApprovedLeave
				: approvedUnits > 0 && (attendance == null || dateOnly > today) ? AttendanceTrackingStatus.ApprovedHalfDayLeave
				: dateOnly > today ? AttendanceTrackingStatus.NotMarked
				: attendance != null ? AttendanceTrackingFormatting.ResolveEmployeeWiseStatus(attendance, false, summary)
				: AttendanceTrackingFormatting.ResolveEmployeeWiseStatus(null, hasRejectedLeave, summary);
			if (!outsideEmployment && !dayOff) summary.ApprovedLeave += approvedUnits;
			var isoDate = AttendanceTrackingFormatting.BuildDateIsoString(date, attendance?.TimeIn?.Offset);
			if (input.Status.HasValue && status != input.Status.Value)
			{
				continue;
			}

			var item = new AttendanceEmployeeWiseItem
			{
				Date = isoDate,
				Day = date.DayOfWeek.ToString(),
				InTime = attendance?.TimeIn?.ToString("o"),
				OutTime = attendance?.TimeOut?.ToString("o"),
				HoursWorked = AttendanceTrackingFormatting.CalculateHoursWorked(attendance?.TimeIn, attendance?.TimeOut),
				Description = outsideEmployment ? (dateOnly < employmentStart ? "Before joining" : "Outside employment")
					: calendarDay.Holiday is { } holiday ? attendance?.HolidayWorkReason != null ? $"{holiday.Name} (worked)" : holiday.Name
					: calendarDay.IsWeeklyOff ? WorkedOn(attendance) ? "Weekly off (worked)" : "Weekly off"
					: (approvedUnits == 1m ? "Leave Approved"
					: approvedUnits > 0 ? "Approved half-day leave" : status == AttendanceTrackingStatus.RejectedLeave ? "Leave Rejected" : attendance?.Remarks),
				Status = status
			};

			if (!AttendanceTrackingFormatting.MatchesEmployeeWiseSearch(item, input.Search))
			{
				continue;
			}

			items.Add(item);
		}

		var totalCount = items.Count;
		var skipCount = (input.Page - 1) * input.PageSize;
		var pagedItems = items.Skip(skipCount).Take(input.PageSize).ToList();

		return new AttendanceEmployeeWiseResponse
		{
			TotalCount = totalCount,
			CurrentPage = input.Page,
			PageSize = input.PageSize,
			TotalPages = totalCount == 0 ? 0 : (int)Math.Ceiling((double)totalCount / input.PageSize),
			AttendanceSummary = summary,
			Items = pagedItems
		};
	}

	private static bool WorkedOn(EmployeeAttendance? attendance) =>
		attendance?.StatusType is EmployeeAttendanceStatusType.Present or EmployeeAttendanceStatusType.HalfDayLeave;
}
