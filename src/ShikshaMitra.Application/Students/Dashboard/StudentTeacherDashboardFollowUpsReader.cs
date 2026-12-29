using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false), Authorize(P.Attendance_Reports.View)]
public class StudentTeacherDashboardFollowUpsReader(StudentTeacherDashboardScope scope, IRepository<AcademicYear, Guid> years,
	AttendancePolicyResolver policies, AttendanceApplicabilityResolver applicability, AttendanceRegisterQueryService reports,
	StudentPrincipalDashboardAttendanceDetailsReader absenceDetails) : ApplicationService
{
	public async Task<StudentTeacherDashboardFollowUpsDto> ReadAsync(Guid academicYearId, Guid? divisionId, DateOnly? schoolDate, DateOnly? from)
	{
		var (_, classes) = await scope.ReadAsync(academicYearId, divisionId);
		var year = await years.GetAsync(item => item.Id == academicYearId && item.TenantId == CurrentTenant.Id);
		var now = Clock.Now;
		var policy = await policies.ResolveAsync(academicYearId, now.Date);
		var today = DateOnly.FromDateTime(AttendanceSchoolDate.Today(policy.Options, now));
		var asOf = schoolDate ?? today;
		var period = ResolveRange(DateOnly.FromDateTime(year.StartDate), DateOnly.FromDateTime(year.EndDate), today, asOf, from);
		var result = new StudentTeacherDashboardFollowUpsDto
		{
			SchoolDate = asOf,
			RepeatedAbsenceDetailsVisible = await absenceDetails.CanReadIdentityAsync(academicYearId)
		};
		if (period is not { } range) return result;
		(result.From, result.To) = range;
		if (classes.Count == 0) return result;

		var selected = classes.Count == 1 ? classes[0] : null;
		var start = range.From.ToDateTime(TimeOnly.MinValue);
		var end = range.To.ToDateTime(TimeOnly.MinValue);
		result.ReportHref = ReportLink(academicYearId, range.From, range.To, selected);
		if (!result.RepeatedAbsenceDetailsVisible) return result;

		// Re-check the exact active assignments and academic scope at the owning attendance query boundary.
		var input = new AttendanceRegisterInput
		{
			AcademicYearId = academicYearId, AssignedClassesOnly = true, BoardId = selected?.BoardId,
			EducationMediumId = selected?.MediumId, StandardId = selected?.StandardId,
			DivisionId = selected?.DivisionId, StartDate = start, EndDate = end
		};
		var paths = await reports.GetExportPathsAsync(input);
		if (!paths.SetEquals(classes.Select(item => (item.StandardId, item.DivisionId)))) throw new AbpAuthorizationException();
		var calendars = await applicability.LoadManyAsync(academicYearId, paths.ToArray(), start, end);
		bool IsKnownNonWorking(Guid division, DateOnly date)
		{
			var day = calendars[division].For(Guid.Empty, date.ToDateTime(TimeOnly.MinValue), today.ToDateTime(TimeOnly.MinValue));
			return !day.IsExpected && !day.IsProvisional;
		}
		var streaks = new List<StudentPrincipalAbsenceStreak>();
		await reports.ReadStrengthBatchesAsync(input, (start, end), calendars, batch =>
		{
			streaks.AddRange(StudentPrincipalAttendanceStreak.Read(batch, range.To, IsKnownNonWorking));
			return Task.CompletedTask;
		}, consolidateByEnrollmentDate: false);
		var byDivision = classes.ToDictionary(item => item.DivisionId);
		var classNames = classes.GroupBy(item => item.StandardId).ToDictionary(group => group.Key, group => group.First().ClassName);
		var divisionNames = classes.ToDictionary(item => item.DivisionId, item => item.DivisionName);
		result.RepeatedAbsences = await absenceDetails.ReadAsync(streaks, range.From, range.To, policy.Options.SchoolTimeZone,
			classNames, divisionNames, (_, division) => ReportLink(academicYearId, range.From, range.To, byDivision[division]));
		return result;
	}

	internal static (DateOnly From, DateOnly To)? ResolveRange(DateOnly yearStart, DateOnly yearEnd, DateOnly today,
		DateOnly schoolDate, DateOnly? from)
	{
		if (schoolDate > today || from is { } start && (start < yearStart || schoolDate > yearEnd || start > schoolDate ||
			schoolDate.DayNumber - start.DayNumber >= 31))
			throw new BusinessException(AttendanceOperationErrorCodes.InvalidDateRange);
		if (schoolDate < yearStart || schoolDate > yearEnd) return null;
		var first = from ?? schoolDate.AddDays(-29);
		return (first < yearStart ? yearStart : first, schoolDate);
	}

	private static string ReportLink(Guid yearId, DateOnly from, DateOnly to, StudentTeacherDashboardClassDto? selected)
	{
		var path = $"/student/attendance/reports?year={yearId:D}&assignedOnly=1&from={from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&to={to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
		if (selected != null)
			path += $"&board={selected.BoardId:D}&medium={selected.MediumId:D}&class={selected.StandardId:D}&division={selected.DivisionId:D}";
		return path;
	}
}
