using System;
using System.Threading.Tasks;
using ShikshaMitra.Students.Attendance;

namespace ShikshaMitra.Students.Dashboard;

internal sealed record StudentDashboardTaskDates(DateTime Now, DateTime NextSchoolDay, DateOnly SchoolDate, string TimeZone)
{
	public static async Task<StudentDashboardTaskDates> ResolveAsync(AttendancePolicyResolver resolver, Guid academicYearId, DateTime instant)
	{
		var policy = await resolver.ResolveAsync(academicYearId, instant.Date);
		var timeZone = TimeZoneInfo.FindSystemTimeZoneById(policy.Options.SchoolTimeZone);
		var now = instant.ToUniversalTime();
		var today = TimeZoneInfo.ConvertTimeFromUtc(now, timeZone).Date;
		var end = TimeZoneInfo.ConvertTimeToUtc(today.AddDays(1), timeZone);
		return new(now, end, DateOnly.FromDateTime(today), policy.Options.SchoolTimeZone);
	}
}
