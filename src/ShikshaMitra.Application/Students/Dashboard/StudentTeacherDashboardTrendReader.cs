using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false), Authorize(P.Attendance_Reports.View)]
public class StudentTeacherDashboardTrendReader(StudentTeacherDashboardScope scope, IRepository<AcademicYear, Guid> years,
	AttendancePolicyResolver policies, AttendanceRegisterQueryService reports) : ApplicationService
{
	public async Task<StudentTeacherDashboardTrendDto> ReadAsync(Guid academicYearId, Guid? divisionId, DateOnly? from, DateOnly? to)
	{
		var (_, classes) = await scope.ReadAsync(academicYearId, divisionId);
		var year = await years.GetAsync(year => year.Id == academicYearId && year.TenantId == CurrentTenant.Id);
		var now = Clock.Now;
		var policy = await policies.ResolveAsync(academicYearId, now.Date);
		var today = DateOnly.FromDateTime(AttendanceSchoolDate.Today(policy.Options, now));
		var range = ResolveRange(DateOnly.FromDateTime(year.StartDate), DateOnly.FromDateTime(year.EndDate), today, from, to);
		var result = new StudentTeacherDashboardTrendDto { Threshold = new AttendancePolicyOptions().LowAttendanceThreshold };
		if (range is not { } period) return result;
		(result.From, result.To) = period;
		if (classes.Count == 0) return result;

		var selected = classes.Count == 1 ? classes[0] : null;
		var trend = await reports.ReadTrendAsync(new()
		{
			AcademicYearId = academicYearId, BoardId = selected?.BoardId, EducationMediumId = selected?.MediumId,
			StandardId = selected?.StandardId, DivisionId = selected?.DivisionId,
			StartDate = period.From.ToDateTime(TimeOnly.MinValue), EndDate = period.To.ToDateTime(TimeOnly.MinValue)
		}, classes.Select(item => item.DivisionId).ToArray());
		result.BelowTargetCount = trend.BelowTargetCount;
		result.Points = trend.Points(period.From, period.To).Select(point => new StudentTeacherDashboardTrendPointDto(point.Date, point.Percentage)).ToList();
		var start = period.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		var end = period.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		var href = $"/student/attendance/reports?year={academicYearId:D}&assignedOnly=1&from={start}&to={end}";
		if (selected != null)
			href += $"&board={selected.BoardId:D}&medium={selected.MediumId:D}&class={selected.StandardId:D}&division={selected.DivisionId:D}";
		result.ReportHref = href;
		result.BelowTargetHref = href + "&belowTarget=1";
		return result;
	}

	internal static (DateOnly From, DateOnly To)? ResolveRange(DateOnly yearStart, DateOnly yearEnd, DateOnly today,
		DateOnly? from, DateOnly? to)
	{
		if (from.HasValue || to.HasValue)
		{
			if (from is not { } start || to is not { } end || start < yearStart || end > yearEnd || end > today ||
				end < start || end.DayNumber - start.DayNumber >= 31)
				throw new BusinessException(AttendanceOperationErrorCodes.InvalidDateRange);
			return (start, end);
		}

		var weekStart = today.AddDays(-((7 + (int)today.DayOfWeek - (int)DayOfWeek.Monday) % 7));
		var previousMonday = weekStart.AddDays(-7);
		var previousSunday = weekStart.AddDays(-1);
		var first = previousMonday < yearStart ? yearStart : previousMonday;
		var last = previousSunday > yearEnd ? yearEnd : previousSunday;
		return first <= last ? (first, last) : null;
	}
}
