using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.StudentNotificationEventKeys;

namespace ShikshaMitra.Students.Notifications;

[RemoteService(false), ExposeServices(typeof(INotificationDueSource))]
public sealed class StudentLowAttendanceDigestDueSource(ICurrentTenant tenant, IRepository<NotificationRule, Guid> rules,
	IRepository<Division, Guid> divisions, IAttendanceDayRepository days, IAttendanceEntryRepository entries, IAsyncQueryableExecuter queries)
	: INotificationDueSource, ITransientDependency
{
	public string SourceType => DigestSource;
	public string ScanKey => LowAttendanceDigest;
	public IReadOnlyCollection<string> ScheduledEventKeys { get; } = Array.AsReadOnly(new[] { LowAttendanceDigest });

	public async Task<NotificationDueSourcePage> ReadPageAsync(NotificationDueScanRequest request, CancellationToken token)
	{
		var school = request.TenantId;
		if (school == Guid.Empty || school != tenant.Id) return new([], null);
		if (request.PageSize is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(request));
		if (StudentLowAttendanceDigestWindow.DueAt(request.Now) is not { } window) return new([], null);

		var enabled = (await rules.GetQueryableAsync()).Where(row => row.TenantId == school && row.IsEnabled &&
			row.EventKey == LowAttendanceDigest);
		if (!await queries.AnyAsync(enabled, token)) return new([], null);
		var startDate = window.Start.ToDateTime(TimeOnly.MinValue);
		var endDate = window.End.ToDateTime(TimeOnly.MinValue);
		// A complete low percentage needs at least one eligible submitted observation with lost credit.
		var observations = (await entries.GetQueryableAsync()).Where(entry => entry.TenantId == school &&
			entry.ExpectedAtSubmission != false && !entry.ExcludedFromPercentage &&
			(entry.Status == AttendanceStatus.Absent || entry.Status == AttendanceStatus.Present &&
				(entry.PresentCredit ?? 1) < entry.DenominatorCredit));
		var submitted = (await days.GetQueryableAsync()).Where(day => day.TenantId == school && day.IsSubmitted &&
			day.Date >= startDate && day.Date <= endDate && observations.Any(entry => entry.AttendanceDayId == day.Id));
		var scoped = from division in await divisions.GetQueryableAsync()
			let standard = division.Standard
			let stage = standard.EducationMediumStage
			let medium = stage.EducationMedium
			let board = medium.EducationBoard
			let year = board.AcademicYear
			where division.TenantId == school && standard.TenantId == school && stage.TenantId == school &&
				medium.TenantId == school && board.TenantId == school && year.TenantId == school &&
				year.StartDate.Date <= endDate && year.EndDate.Date >= startDate &&
				submitted.Any(day => day.DivisionId == division.Id && day.StandardId == standard.Id && day.AcademicYearId == year.Id) &&
				enabled.Any(rule => (!rule.AcademicYearId.HasValue || rule.AcademicYearId == year.Id) &&
					(!rule.BoardId.HasValue || rule.BoardId == board.Id) && (!rule.MediumId.HasValue || rule.MediumId == medium.Id) &&
					(!rule.ClassId.HasValue || rule.ClassId == standard.Id) && (!rule.DivisionId.HasValue || rule.DivisionId == division.Id))
			select new { DivisionId = division.Id, ClassId = standard.Id, AcademicYearId = year.Id, BoardId = board.Id, MediumId = medium.Id };

		if (request.Continuation is { } continuation && StudentLowAttendanceDigestWindow.DueAt(request.CycleStartedAt)?.Start == window.Start)
		{
			if (!Guid.TryParseExact(continuation, "N", out var last) || last == Guid.Empty)
				throw new BusinessException(NotificationErrorCodes.StateConflict);
			scoped = scoped.Where(row => row.DivisionId.CompareTo(last) > 0);
		}

		var page = await queries.ToListAsync(scoped.OrderBy(row => row.DivisionId).Take(request.PageSize + 1), token);
		var candidates = page.Take(request.PageSize).Select(row => new NotificationDueSourceCandidate(ScanKey, row.DivisionId,
			window.Revision, new(row.AcademicYearId, row.BoardId, row.MediumId, row.ClassId, row.DivisionId),
			window.OccurrenceAt, window.ExpiresAt, NotificationDueTimeMode.FixedOccurrence)).ToArray();
		var next = page.Count > request.PageSize ? page[request.PageSize - 1].DivisionId.ToString("N") : null;
		return new(candidates, next);
	}
}
