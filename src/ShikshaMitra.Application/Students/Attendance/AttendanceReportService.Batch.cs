using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments;

namespace ShikshaMitra.Students.Attendance;

public partial class AttendanceReportService
{
	internal async Task<AttendanceReportBatch> BuildManyAsync(Guid yearId, DateTime start, DateTime end,
		IReadOnlyCollection<AttendanceReportSliceRequest> requests, bool includeDaily, bool includeStrengthFacts = false,
		IReadOnlyDictionary<Guid, AttendanceApplicabilityContext>? strengthContexts = null, AttendanceReportIdentity? knownIdentity = null,
		bool includeUnresolvedStrengthFacts = false)
	{
		var allowedPaths = await scope.GetAllowedAttendancePathsAsync(yearId,
			requests.Select(request => (request.StandardId, request.DivisionId)).Distinct().ToArray());
		var allowed = new List<AttendanceReportSliceRequest>();
		var partial = new HashSet<Guid>();
		foreach (var request in requests)
		{
			if (allowedPaths.Contains((request.StandardId, request.DivisionId)))
				allowed.Add(request);
			else
			{
				// Register/dashboard have always retained accessible historical slices while
				// marking enrollments with another denied path as provisional.
				partial.UnionWith(request.Members.Select(member => member.Id));
			}
		}
		return new(allowed.Count == 0 ? [] : await BuildAuthorizedAsync(yearId, start, end, allowed, includeDaily,
			includeStrengthFacts, strengthContexts, knownIdentity, includeUnresolvedStrengthFacts), partial);
	}

	internal async Task<AttendanceStrengthCalendar> ReadStrengthCalendarAsync(Guid yearId, DateTime start, DateTime end,
		IReadOnlySet<(Guid Standard, Guid Division)> paths)
	{
		if (paths.Count == 0) return new(new Dictionary<Guid, AttendanceApplicabilityContext>(), new Dictionary<Guid, HashSet<DateTime>>());
		var contexts = await applicability.LoadManyAsync(yearId, paths, start, end);
		var schoolToday = AttendanceSchoolDate.Today(new AttendancePolicyOptions(), Clock.Now);
		var applicableDays = new Dictionary<Guid, HashSet<DateTime>>();
		foreach (var path in paths)
		{
			var calendar = contexts[path.Division];
			var applicable = new HashSet<DateTime>();
			for (var date = start; date <= end && date <= schoolToday; date = date.AddDays(1))
				if (calendar.For(Guid.Empty, date, schoolToday).IsExpected) applicable.Add(date);
			applicableDays[path.Division] = applicable;
		}
		var submitted = await AsyncExecuter.ToListAsync(FilterPaths(await days.GetQueryableAsync(), paths).Where(day =>
			day.TenantId == CurrentTenant.Id && day.AcademicYearId == yearId && day.IsSubmitted &&
			day.Date >= start && day.Date <= end && day.Date <= schoolToday)
			.Select(day => new { day.DivisionId, day.Date }));
		foreach (var day in submitted) applicableDays[day.DivisionId].Add(day.Date.Date);
		return new(contexts, applicableDays);
	}

	private static IQueryable<AttendanceDay> FilterPaths(IQueryable<AttendanceDay> query,
		IReadOnlyCollection<AttendanceReportSliceRequest> requests) => FilterPaths(query,
		requests.Select(request => (request.StandardId, request.DivisionId)).Distinct().ToArray());

	private static IQueryable<AttendanceDay> FilterPaths(IQueryable<AttendanceDay> query,
		IReadOnlyCollection<(Guid StandardId, Guid DivisionId)> paths)
	{
		// Keep exact authorized class/division pairs in SQL. Independent IN lists can
		// accidentally read a different historical combination of these dimensions.
		var day = Expression.Parameter(typeof(AttendanceDay), "day");
		Expression predicate = Expression.Constant(false);
		foreach (var path in paths)
		{
			var match = Expression.AndAlso(
				Expression.Equal(Expression.Property(day, nameof(AttendanceDay.StandardId)), Expression.Constant(path.StandardId)),
				Expression.Equal(Expression.Property(day, nameof(AttendanceDay.DivisionId)), Expression.Constant(path.DivisionId)));
			predicate = Expression.OrElse(predicate, match);
		}
		return query.Where(Expression.Lambda<Func<AttendanceDay, bool>>(predicate, day));
	}
}

internal sealed record AttendanceReportSliceRequest(Guid StandardId, Guid DivisionId, IReadOnlyCollection<StudentEnrollment> Members);
internal sealed record AttendanceReportSlice(Guid StandardId, Guid DivisionId, List<AttendanceSummaryDto> Rows, List<AttendanceDatedStrengthFact>? StrengthFacts);
internal sealed record AttendanceReportBatch(List<AttendanceReportSlice> Slices, HashSet<Guid> PartialEnrollmentIds);
internal sealed record AttendanceDatedStrengthFact(Guid StudentId, Guid EnrollmentId, Guid StandardId, Guid DivisionId, DateTime Date,
	bool DatedPlacement, bool Submitted, bool MarkConflict, AttendanceStatus Status, bool ApprovedLeave, double PresentCredit, double DenominatorCredit)
{
	public bool ExpectedForPercentage { get; init; }
	public bool RecordedForPercentage { get; init; }
	public bool ProvisionalForPercentage { get; init; }
	public bool RegisterExpected { get; init; } = true;
}
internal sealed record AttendanceStrengthCalendar(IReadOnlyDictionary<Guid, AttendanceApplicabilityContext> Contexts,
	IReadOnlyDictionary<Guid, HashSet<DateTime>> ApplicableDays);
