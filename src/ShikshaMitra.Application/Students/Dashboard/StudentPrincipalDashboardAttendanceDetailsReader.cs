using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
public class StudentPrincipalDashboardAttendanceDetailsReader(IStudentRepository students, StudentRecordsEnrollmentScopeService enrollmentScope,
	StudentRecordsPolicyResolver recordsPolicies, StudentRecordsAccessService recordsAccess, IStudentLeaveRepository leaves) : ApplicationService
{
	internal async Task<bool> CanReadIdentityAsync(Guid yearId) =>
		!(await recordsPolicies.ResolveAsync(yearId)).Policy.IsMasked("Identity", await recordsAccess.GetDatabaseRoleNamesAsync());

	internal async Task<List<StudentPrincipalDashboardRepeatedAbsenceDto>> ReadAsync(IReadOnlyList<StudentPrincipalAbsenceStreak> streaks,
		DateOnly from, DateOnly to, string timeZone, IReadOnlyDictionary<Guid, string> classes, IReadOnlyDictionary<Guid, string> divisions,
		Func<Guid, Guid, string> link)
	{
		if (streaks.Count == 0) return [];
		var source = await enrollmentScope.ApplyStudentScopeAsync(await students.GetQueryableWithoutAutoIncludesAsync());
		var roles = await recordsAccess.GetDatabaseRoleNamesAsync();
		var visible = new Dictionary<Guid, string>();
		var visibleYears = new Dictionary<Guid, bool>();
		bool? nullYearVisible = null;
		foreach (var ids in streaks.Select(streak => streak.StudentId).Distinct().Chunk(1000))
		{
			var candidates = source.Where(student => student.TenantId == CurrentTenant.Id && Enumerable.Contains(ids, student.Id));
			var years = await AsyncExecuter.ToListAsync(candidates.Select(student => student.AcademicYearId).Distinct());
			foreach (var year in years.OfType<Guid>().Where(year => !visibleYears.ContainsKey(year)))
				visibleYears[year] = !(await recordsPolicies.ResolveAsync(year)).Policy.IsMasked("Identity", roles);
			if (years.Contains(null)) nullYearVisible ??= !(await recordsPolicies.ResolveAsync(null)).Policy.IsMasked("Identity", roles);
			var allowed = visibleYears.Where(item => item.Value).Select(item => item.Key).ToArray();
			var allowNull = nullYearVisible == true;
			var named = await AsyncExecuter.ToListAsync(candidates.Where(student => student.AcademicYearId.HasValue
				? Enumerable.Contains(allowed, student.AcademicYearId.Value) : allowNull)
				.Select(student => new { student.Id, student.FirstName, student.MiddleName, student.LastName }));
			foreach (var student in named)
				visible[student.Id] = string.Join(' ', new[] { student.FirstName, student.MiddleName, student.LastName }.Where(name => !string.IsNullOrWhiteSpace(name)));
		}
		if (visible.Count == 0) return [];

		// A leave approved after a register was submitted must also break the current absence run.
		var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
		DateTimeOffset Boundary(DateOnly date) => new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone));
		var approved = new List<AttendanceApprovedLeave>();
		foreach (var ids in visible.Keys.Chunk(1000))
			approved.AddRange(await leaves.GetApprovedForAttendanceAsync(ids, Boundary(from), Boundary(to.AddDays(1)), CurrentTenant.Id));
		var byStudent = approved.ToLookup(leave => leave.StudentId);
		var windows = streaks.SelectMany(streak => streak.Dates).Distinct().ToDictionary(date => date,
			date => (From: Boundary(date), To: Boundary(date.AddDays(1))));
		var result = new List<StudentPrincipalDashboardRepeatedAbsenceDto>();
		foreach (var streak in streaks.Where(streak => visible.ContainsKey(streak.StudentId)))
		{
			var dates = streak.Dates.TakeWhile(date => !byStudent[streak.StudentId].Any(leave =>
				leave.LeaveDate < windows[date].To && (leave.EndDate ?? leave.LeaveDate) >= windows[date].From)).ToList();
			if (dates.Count < StudentPrincipalAttendanceStreak.MinimumDays) continue;
			result.Add(new(streak.StudentId, streak.EnrollmentId, visible[streak.StudentId], streak.StandardId, streak.DivisionId,
				classes[streak.StandardId], divisions[streak.DivisionId], dates.Count, dates[^1], dates[0], link(streak.StandardId, streak.DivisionId)));
		}
		return result.GroupBy(row => row.StudentId).Select(group => group.OrderByDescending(row => row.To).ThenByDescending(row => row.ConsecutiveDays).First())
			.OrderByDescending(row => row.ConsecutiveDays).ThenBy(row => row.StudentName, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.StudentId).ToList();
	}
}
