using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.StudentEnrollments;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.EntityFrameworkCore.Students.Attendance;

[ExposeServices(typeof(IStudentAttendanceSnapshotReader))]
public class EfCoreStudentAttendanceSnapshotReader(IDbContextProvider<ShikshaMitraDbContext> contexts,
	ICurrentTenant tenant, ICancellationTokenProvider cancellation)
	: IStudentAttendanceSnapshotReader, ITransientDependency, IUnitOfWorkEnabled
{
	public async Task<(List<AcademicCalendar> Calendars, List<AcademicCalendarDay> Days, List<AcademicCalendarSetting> Settings)>
		ReadCalendarAsync(Guid yearId, Guid?[] mediumIds, DateTime from, DateTime to)
	{
		var school = tenant.Id ?? throw new BusinessException(AttendancePolicyErrorCodes.TenantRequired);
		var db = await contexts.GetDbContextAsync();
		var calendars = await db.Set<AcademicCalendar>().IgnoreAutoIncludes().Where(x => x.TenantId == school &&
			x.Status == CalendarStatus.Published && (x.AcademicYearId == yearId || x.AcademicYearId == null) &&
			(Enumerable.Contains(mediumIds, x.AcademicMediumId) || x.AcademicMediumId == null) &&
			x.StartDate <= to && x.EndDate >= from).ToListAsync(cancellation.Token);
		var calendarIds = calendars.Select(x => x.Id).ToArray();
		List<AcademicCalendarDay> days = calendarIds.Length == 0 ? [] : await db.Set<AcademicCalendarDay>().IgnoreAutoIncludes()
			.Where(x => x.TenantId == school && Enumerable.Contains(calendarIds, x.AcademicCalendarId) &&
				x.Date >= from && x.Date <= to && x.Status != CalendarDayStatus.Cancelled).ToListAsync(cancellation.Token);
		var settings = await db.Set<AcademicCalendarSetting>().IgnoreAutoIncludes().Where(x => x.TenantId == school &&
			(x.AcademicYearId == yearId || x.AcademicYearId == null) && (Enumerable.Contains(mediumIds, x.AcademicMediumId) ||
			x.AcademicMediumId == null)).ToListAsync(cancellation.Token);
		return (calendars, days, settings);
	}

	public async Task<(List<AttendanceDay> Headers, List<StudentEnrollment> Candidates, List<AttendanceEntry> Observations)>
		ReadRegistersAsync(Guid yearId, Guid[] divisionIds, DateTime from, DateTime to)
	{
		var school = tenant.Id ?? throw new BusinessException(AttendancePolicyErrorCodes.TenantRequired);
		var db = await contexts.GetDbContextAsync();
		var headers = await db.Set<AttendanceDay>().IgnoreAutoIncludes().Where(d => d.TenantId == school &&
			d.AcademicYearId == yearId && d.Date >= from && d.Date <= to && Enumerable.Contains(divisionIds, d.DivisionId))
			.ToListAsync(cancellation.Token);
		var headerIds = headers.Select(d => d.Id).ToArray();
		var entries = db.Set<AttendanceEntry>().IgnoreAutoIncludes().Where(e => e.TenantId == school);
		// Include former placements even when the current directory no longer lists the student in this division.
		var historicalIds = entries.Where(e => Enumerable.Contains(headerIds, e.AttendanceDayId) && e.EnrollmentId.HasValue)
			.Select(e => e.EnrollmentId!.Value);
		var candidates = await db.Set<StudentEnrollment>().IgnoreAutoIncludes().Where(e => e.TenantId == school && e.AcademicYearId == yearId &&
			(e.DivisionId.HasValue && Enumerable.Contains(divisionIds, e.DivisionId.Value) ||
				e.AttendancePlacementDivisionIds.Any(id => Enumerable.Contains(divisionIds, id)) || historicalIds.Contains(e.Id)))
			.ToListAsync(cancellation.Token);
		var candidateIds = candidates.Select(enrollment => enrollment.Id).ToArray();
		// Other registers contribute only conflicting marks for the selected enrollment cohort.
		var observations = await entries.Where(e => Enumerable.Contains(headerIds, e.AttendanceDayId) ||
			e.SchoolDate >= from && e.SchoolDate <= to && e.EnrollmentId.HasValue && Enumerable.Contains(candidateIds, e.EnrollmentId.Value))
			.ToListAsync(cancellation.Token);
		return (headers, candidates, observations);
	}
}
