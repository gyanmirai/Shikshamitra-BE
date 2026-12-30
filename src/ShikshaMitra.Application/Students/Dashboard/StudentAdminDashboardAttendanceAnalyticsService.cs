using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
[Authorize(P.Dashboard.View)]
[Authorize(P.Attendance_Reports.View)]
[Authorize(ShikshaMitraModulePermissions.Students)]
[Authorize(ShikshaMitraSubModulePermissions.StudentDashboard)]
public class StudentAdminDashboardAttendanceAnalyticsService(IStudentModuleDashboardAppService dashboard,
	IUserScopeAccessService scopes, IRepository<AcademicYear, Guid> years, StudentDirectoryOptionsService options,
	AttendancePolicyResolver policies, AttendanceApplicabilityResolver applicability, AttendanceRegisterQueryService registers,
	IAttendanceDayRepository days, StudentPrincipalDashboardAttendanceDetailsReader principalDetails) : ApplicationService, IStudentAdminDashboardAttendanceAnalyticsService
{
	public async Task<StudentAdminDashboardAttendanceAnalyticsDto> ReadAsync(Guid academicYearId, Guid? boardId, Guid? mediumId,
		Guid? standardId, Guid? divisionId, DateOnly? from, DateOnly? to, string groupBy) =>
		(await ReadScopedAsync(academicYearId, boardId, mediumId, standardId, divisionId, from, to, groupBy, false)).Analytics;

	public async Task<StudentAdminDashboardAttendanceAnalyticsDto> ReadStaffAsync(Guid academicYearId, Guid? boardId, Guid? mediumId,
		Guid? standardId, Guid? divisionId, DateOnly? from, DateOnly? to, string groupBy) =>
		(await ReadScopedAsync(academicYearId, boardId, mediumId, standardId, divisionId, from, to, groupBy, false, true)).Analytics;

	public async Task<StudentPrincipalDashboardAttendanceInsightsDto> ReadPrincipalInsightsAsync(Guid academicYearId, Guid? boardId, Guid? mediumId,
		Guid? standardId, Guid? divisionId, DateOnly? from, DateOnly? schoolDate) =>
		(await ReadScopedAsync(academicYearId, boardId, mediumId, standardId, divisionId, from, schoolDate, "week", true)).Insights!;

	private async Task<(StudentAdminDashboardAttendanceAnalyticsDto Analytics, StudentPrincipalDashboardAttendanceInsightsDto? Insights)> ReadScopedAsync(
		Guid academicYearId, Guid? boardId, Guid? mediumId, Guid? standardId, Guid? divisionId, DateOnly? from, DateOnly? to, string groupBy, bool insights, bool staff = false)
	{
		var context = await dashboard.GetContextAsync();
		if ((staff ? !context.IsCommonStaff : context.Mode is not ("admin" or "principal")) || insights && context.Mode != "principal" ||
			!context.Links.Any(link => link.Id == "attendance-reports") || !CurrentTenant.Id.HasValue)
			throw new AbpAuthorizationException();
		var scope = await scopes.GetCurrentUserScopeAsync();
		if (!scope.HasAnyAccess || !scope.HasTenantWideScope() && !scope.AcademicYearIds.Contains(academicYearId))
			throw new AbpAuthorizationException();
		var year = await years.FindAsync(item => item.Id == academicYearId && item.TenantId == CurrentTenant.Id);
		if (year == null) throw new AbpAuthorizationException();
		if (groupBy is not ("day" or "week" or "month")) throw new BusinessException("Students:Records:InvalidDirectoryQuery");

		var hierarchy = await options.GetAsync(academicYearId);
		var boards = hierarchy.Boards.Where(item => !boardId.HasValue || item.Id == boardId).Select(item => item.Id).ToHashSet();
		var mediums = hierarchy.Mediums.Where(item => item.ParentId.HasValue && boards.Contains(item.ParentId.Value) &&
			(!mediumId.HasValue || item.Id == mediumId)).Select(item => item.Id).ToHashSet();
		var standards = hierarchy.Standards.Where(item => item.ParentId.HasValue && mediums.Contains(item.ParentId.Value) &&
			(!standardId.HasValue || item.Id == standardId)).ToDictionary(item => item.Id, item => item.Name);
		var divisions = hierarchy.Divisions.Where(item => item.ParentId.HasValue && standards.ContainsKey(item.ParentId.Value) &&
			(!divisionId.HasValue || item.Id == divisionId)).ToList();
		if (boardId.HasValue && !boards.Contains(boardId.Value) || mediumId.HasValue && !mediums.Contains(mediumId.Value) ||
			standardId.HasValue && !standards.ContainsKey(standardId.Value) || divisionId.HasValue && divisions.All(item => item.Id != divisionId.Value))
			throw new AbpAuthorizationException();

		var now = Clock.Now;
		var policy = await policies.ResolveAsync(academicYearId, now.Date);
		var today = DateOnly.FromDateTime(AttendanceSchoolDate.Today(policy.Options, now));
		var yearStart = DateOnly.FromDateTime(year.StartDate);
		var yearEnd = DateOnly.FromDateTime(year.EndDate);
		var asOf = to ?? today;
		if (insights && asOf > today) throw new BusinessException(AttendanceOperationErrorCodes.InvalidDateRange);
		var range = insights && !from.HasValue
			? ResolveRange(yearStart, yearEnd, asOf, null, null)
			: ResolveRange(yearStart, yearEnd, today, from, to);
		var result = new StudentAdminDashboardAttendanceAnalyticsDto { GeneratedAt = now, TimeZone = policy.Options.SchoolTimeZone };
		var detail = insights ? new StudentPrincipalDashboardAttendanceInsightsDto { SchoolDate = asOf, GeneratedAt = now,
			TimeZone = policy.Options.SchoolTimeZone, RepeatedAbsenceDetailsVisible = await principalDetails.CanReadIdentityAsync(academicYearId) } : null;
		if (range is not { } period) return (result, detail);
		(result.From, result.To) = period;
		var start = period.From.ToDateTime(TimeOnly.MinValue);
		var end = period.To.ToDateTime(TimeOnly.MinValue);
		var filter = new StudentModuleDashboardFilter(academicYearId, boardId, mediumId, standardId, divisionId);
		var rangePath = "/student/attendance/reports?from=" + period.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) +
			"&to=" + period.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		result.ReportHref = filter.Link(rangePath);
		if (detail != null) { detail.From = period.From; detail.To = period.To; detail.ReportHref = result.ReportHref; }
		var input = new AttendanceRegisterInput { AcademicYearId = academicYearId, BoardId = boardId, EducationMediumId = mediumId,
			StandardId = standardId, DivisionId = divisionId, StartDate = start, EndDate = end };
		var paths = await registers.GetExportPathsAsync(input);
		if (paths.Any(path => !standards.ContainsKey(path.Standard) || !divisions.Any(item => item.Id == path.Division && item.ParentId == path.Standard)))
			throw new AbpAuthorizationException();

		var principal = context.Mode == "principal";
		var labels = divisions.ToDictionary(item => item.Id, item => item.Name);
		var accumulator = new StudentAdminAttendanceAnalyticsAccumulator(includeDivisions: principal, includeSeries: !insights);
		var submitted = new HashSet<DashboardAttendanceRegisterKey>();
		var streaks = new List<StudentPrincipalAbsenceStreak>();
		if (paths.Count > 0)
		{
			// All report batches share one scoped calendar and query the same owning dated membership/credit semantics.
			var calendars = await applicability.LoadManyAsync(academicYearId, paths.ToArray(), start, end);
			bool IsKnownNonWorking(Guid division, DateOnly date)
			{
				var day = calendars[division].For(Guid.Empty, date.ToDateTime(TimeOnly.MinValue), today.ToDateTime(TimeOnly.MinValue));
				return !day.IsExpected && !day.IsProvisional;
			}
			await registers.ReadStrengthBatchesAsync(input, (start, end), calendars, batch =>
			{
				accumulator.AddBatch(batch);
				if (detail?.RepeatedAbsenceDetailsVisible == true)
					streaks.AddRange(StudentPrincipalAttendanceStreak.Read(batch, period.To, IsKnownNonWorking));
				return Task.CompletedTask;
			}, consolidateByEnrollmentDate: false);
			var divisionIds = paths.Select(path => path.Division).ToArray();
			var submittedRows = await AsyncExecuter.ToListAsync((await days.GetQueryableAsync()).Where(day =>
				day.TenantId == CurrentTenant.Id && day.AcademicYearId == academicYearId && day.Date >= start && day.Date <= end &&
				day.IsSubmitted && Enumerable.Contains(divisionIds, day.DivisionId))
				.Select(day => new { day.StandardId, day.DivisionId, day.Date }));
			submitted = submittedRows.Where(row => paths.Contains((row.StandardId, row.DivisionId)))
				.Select(row => new DashboardAttendanceRegisterKey(row.StandardId, row.DivisionId, DateOnly.FromDateTime(row.Date))).ToHashSet();
		}
		if (!insights) result.Points = accumulator.Points(period.From, period.To, groupBy, submitted);
		result.Classes = principal
			? accumulator.Divisions(submitted, standards, labels, (standard, division) => (filter with { StandardId = standard, DivisionId = division }).Link(rangePath))
			: accumulator.Classes(submitted, standards, id => (filter with { StandardId = id }).Link(rangePath));
		if (detail != null)
		{
			detail.LowAttendanceClasses = result.Classes.Where(row => row.ExpectedRegisters > 0 && row.ExpectedRegisters == row.SubmittedRegisters &&
				row.Coverage.HasValue && row.AttendanceRate is < 90).OrderBy(row => row.AttendanceRate).ToList();
			if (detail.RepeatedAbsenceDetailsVisible)
				detail.RepeatedAbsences = await principalDetails.ReadAsync(streaks, period.From, period.To, detail.TimeZone, standards, labels,
					(standard, division) => (filter with { StandardId = standard, DivisionId = division }).Link(rangePath));
		}
		return (result, detail);
	}

	internal static (DateOnly From, DateOnly To)? ResolveRange(DateOnly yearStart, DateOnly yearEnd, DateOnly today, DateOnly? from, DateOnly? to)
	{
		if (from.HasValue || to.HasValue)
		{
			if (from is not { } start || to is not { } end || start < yearStart || end > yearEnd || end > today ||
				start > end || end.DayNumber - start.DayNumber > 1096)
				throw new BusinessException(AttendanceOperationErrorCodes.InvalidDateRange);
			return (start, end);
		}
		var last = today < yearEnd ? today : yearEnd;
		if (last < yearStart) return null;
		var first = last.AddDays(-29);
		return (first < yearStart ? yearStart : first, last);
	}
}
