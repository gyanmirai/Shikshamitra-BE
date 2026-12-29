using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false), Authorize(P.Attendance_Reports.View)]
public class StudentTeacherDashboardTrendReader(StudentTeacherDashboardScope scope, IRepository<AcademicYear, Guid> years,
	AttendancePolicyResolver policies, AttendanceRegisterQueryService reports, IAttendanceDayRepository days,
	StudentDirectoryQueryService directory, StudentRecordsEnrollmentScopeService enrollmentScope, IStudentRepository students,
	StudentRecordsPolicyResolver recordsPolicies, StudentRecordsAccessService recordsAccess) : ApplicationService
{
	public async Task<StudentTeacherDashboardTrendDto> ReadAsync(Guid academicYearId, Guid? divisionId, DateOnly? from, DateOnly? to)
	{
		var (_, classes) = await scope.ReadAsync(academicYearId, divisionId);
		var year = await years.GetAsync(year => year.Id == academicYearId && year.TenantId == CurrentTenant.Id);
		var now = Clock.Now;
		var policy = await policies.ResolveAsync(academicYearId, now.Date);
		var today = DateOnly.FromDateTime(AttendanceSchoolDate.Today(policy.Options, now));
		var range = ResolveRange(DateOnly.FromDateTime(year.StartDate), DateOnly.FromDateTime(year.EndDate), today, from, to);
		var result = new StudentTeacherDashboardTrendDto { Threshold = policy.Options.LowAttendanceThreshold };
		if (range is not { } period) return result;
		(result.From, result.To) = period;
		if (classes.Count == 0) return result;

		var selected = classes.Count == 1 ? classes[0] : null;
		var classIds = classes.Select(item => item.DivisionId).ToArray();
		var startDate = period.From.ToDateTime(TimeOnly.MinValue);
		var endDate = period.To.ToDateTime(TimeOnly.MinValue);
		var roles = await recordsAccess.GetDatabaseRoleNamesAsync();
		var identityVisible = !(await recordsPolicies.ResolveAsync(academicYearId)).Policy.IsMasked("Identity", roles);
		var analytics = new StudentTeacherAttendanceAnalyticsAccumulator();
		var trend = await reports.ReadTrendAsync(new()
		{
			AcademicYearId = academicYearId, BoardId = selected?.BoardId, EducationMediumId = selected?.MediumId,
			StandardId = selected?.StandardId, DivisionId = selected?.DivisionId,
			StartDate = startDate, EndDate = endDate
		}, classIds, analytics.AddBatch, collectBelowTarget: identityVisible);
		result.BelowTargetCount = trend.BelowTargetCount;
		var byDivision = classes.ToDictionary(item => item.DivisionId);
		string Link(StudentTeacherDashboardClassDto? item = null) => ReportLink(academicYearId, period, item);
		result.ReportHref = Link(selected);
		result.BelowTargetReportHref = result.ReportHref + "&belowTarget=1";
		var registerRows = await AsyncExecuter.ToListAsync((await days.GetQueryableAsync()).Where(day =>
			day.TenantId == CurrentTenant.Id && day.AcademicYearId == academicYearId && day.Date >= startDate && day.Date <= endDate &&
			day.IsSubmitted && Enumerable.Contains(classIds, day.DivisionId))
			.Select(day => new { day.StandardId, day.DivisionId, day.Date }));
		var submitted = registerRows.Where(row => byDivision.TryGetValue(row.DivisionId, out var item) && item.StandardId == row.StandardId)
			.Select(row => new DashboardAttendanceRegisterKey(row.StandardId, row.DivisionId, DateOnly.FromDateTime(row.Date))).ToHashSet();
		var coverage = analytics.Points(period.From, period.To, submitted).ToDictionary(point => point.From);
		result.Points = trend.Points(period.From, period.To).Select(point =>
		{
			var daily = coverage[point.Date];
			var unknown = analytics.HasUnresolvedDay(point.Date);
			return new StudentTeacherDashboardTrendPointDto(point.Date, daily.CoverageComplete ? point.Percentage : null)
			{
				ExpectedRegisters = unknown ? null : daily.ExpectedRegisters,
				SubmittedRegisters = unknown ? null : daily.SubmittedRegisters
			};
		}).ToList();
		result.ExpectedRegisters = analytics.HasUnresolvedRegisters ? null : coverage.Values.Sum(point => point.ExpectedRegisters);
		result.SubmittedRegisters = analytics.HasUnresolvedRegisters ? null : coverage.Values.Sum(point => point.SubmittedRegisters);
		result.Present = analytics.Present;
		result.Absent = analytics.Absent;
		result.ApprovedLeave = analytics.ApprovedLeave;
		var classAnalytics = analytics.Classes(submitted, classes, id => Link(byDivision[id])).ToDictionary(item => item.DivisionId!.Value);
		var canViewStudents = await AuthorizationService.IsGrantedAsync(P.Records_StudentList.View) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubModulePermissions.Records);
		var strength = canViewStudents ? await ReadClassStrengthAsync(academicYearId, classIds) : null;
		result.Classes = classes.Select(item =>
		{
			classAnalytics.TryGetValue(item.DivisionId, out var current);
			var unknown = analytics.HasUnresolvedDivision(item.DivisionId);
			return new StudentTeacherDashboardAnalyticsClassDto
			{
				BoardId = item.BoardId, MediumId = item.MediumId, StandardId = item.StandardId, DivisionId = item.DivisionId,
				BoardName = item.BoardName, MediumName = item.MediumName, ClassName = item.ClassName, DivisionName = item.DivisionName,
				ActiveStudents = strength?.GetValueOrDefault(item.DivisionId), ExpectedRegisters = unknown ? null : current?.ExpectedRegisters ?? 0,
				SubmittedRegisters = unknown ? null : current?.SubmittedRegisters ?? 0,
				AttendanceRate = !unknown && current?.ExpectedRegisters > 0 && current.ExpectedRegisters == current.SubmittedRegisters
					? current.AttendanceRate : null,
				ReportHref = Link(item),
				StudentsHref = canViewStudents ? new StudentModuleDashboardFilter(academicYearId, item.BoardId, item.MediumId, item.StandardId, item.DivisionId)
					.Link("/student/records/directory?population=Active", "class-strength") : null
			};
		}).ToList();
		result.BelowTargetDetailsVisible = identityVisible && await AllBelowTargetIdentitiesVisibleAsync(trend, roles);
		if (result.BelowTargetDetailsVisible)
			result.BelowTargetStudents = trend.BelowTargetEntries.Select(entry =>
			{
				var paths = entry.DivisionIds.Where(byDivision.ContainsKey).Select(id => byDivision[id]).ToList();
				var path = paths.Count == 1 ? paths[0] : null;
				return new StudentTeacherDashboardBelowTargetDto(entry.StudentId, entry.EnrollmentId, entry.Name,
					string.Join(", ", paths.Select(item => item.ClassName).Distinct()),
					string.Join(", ", paths.Select(item => item.DivisionName).Distinct()), entry.Percentage,
					entry.ExpectedDays, entry.RecordedDays, entry.IsProvisional, Link(path ?? selected) + "&belowTarget=1", entry.LastAbsentDate);
			}).OrderBy(entry => entry.Percentage).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.StudentId).ToList();
		return result;
	}

	private static string ReportLink(Guid yearId, (DateOnly From, DateOnly To) period, StudentTeacherDashboardClassDto? item)
	{
		var start = period.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		var end = period.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		var href = $"/student/attendance/reports?year={yearId:D}&assignedOnly=1&from={start}&to={end}";
		return item == null ? href : href + $"&board={item.BoardId:D}&medium={item.MediumId:D}&class={item.StandardId:D}&division={item.DivisionId:D}";
	}

	private async Task<Dictionary<Guid, int>> ReadClassStrengthAsync(Guid yearId, Guid[] divisionIds)
	{
		var request = new StudentDirectoryRequest { AcademicYearId = yearId, Population = "Active", ActiveEnrollmentOnly = true };
		var population = await directory.GetPopulationAsync(request);
		var enrollments = await directory.GetScopedActiveEnrollmentsAsync(request);
		var counts = await AsyncExecuter.ToListAsync(enrollments.Where(enrollment => enrollment.DivisionId.HasValue &&
			Enumerable.Contains(divisionIds, enrollment.DivisionId.Value) && population.Any(student => student.Id == enrollment.StudentId))
			.GroupBy(enrollment => enrollment.DivisionId!.Value).Select(group => new { DivisionId = group.Key, Count = group.Count() }));
		return counts.ToDictionary(item => item.DivisionId, item => item.Count);
	}

	private async Task<bool> AllBelowTargetIdentitiesVisibleAsync(AttendanceReportTrend trend, IReadOnlyCollection<string> roles)
	{
		if (trend.BelowTargetEntries.Count != trend.BelowTargetCount) return false;
		if (trend.BelowTargetCount == 0) return true;
		var scoped = await enrollmentScope.ApplyStudentScopeAsync(await students.GetQueryableWithoutAutoIncludesAsync());
		var ids = trend.BelowTargetEntries.Select(item => item.StudentId).Distinct().ToArray();
		var visibleYears = new Dictionary<Guid, bool>();
		bool? nullYearVisible = null;
		foreach (var batch in ids.Chunk(1000))
		{
			var rows = await AsyncExecuter.ToListAsync(scoped.Where(student => student.TenantId == CurrentTenant.Id && Enumerable.Contains(batch, student.Id))
				.Select(student => new { student.Id, student.AcademicYearId }));
			if (rows.Count != batch.Length) return false;
			foreach (var year in rows.Select(row => row.AcademicYearId).Distinct())
			{
				if (!year.HasValue)
				{
					nullYearVisible ??= !(await recordsPolicies.ResolveAsync(null)).Policy.IsMasked("Identity", roles);
					if (nullYearVisible != true) return false;
				}
				else
				{
					if (!visibleYears.TryGetValue(year.Value, out var visible))
						visibleYears[year.Value] = visible = !(await recordsPolicies.ResolveAsync(year)).Policy.IsMasked("Identity", roles);
					if (!visible) return false;
				}
			}
		}
		return true;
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
