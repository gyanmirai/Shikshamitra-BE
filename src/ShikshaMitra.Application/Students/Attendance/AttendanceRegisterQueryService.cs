using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Attendance;

[RemoteService(false)]
public class AttendanceRegisterQueryService(IRepository<StudentEnrollment, Guid> enrollments,
	StudentRecordsEnrollmentScopeService enrollmentScopes, StudentScopeAccessService scope,
	IAttendanceDayRepository days, IAttendanceEntryRepository entries, AttendanceReportService reports,
	IRepository<Division, Guid> divisions, AttendanceWorkspaceAccessService assignments)
	: ApplicationService, ITransientDependency
{
	public async Task<AttendanceRegisterDto> ReadAsync(AttendanceRegisterInput input, CancellationToken cancellationToken = default)
	{
		using var enrollmentTracking = input.BelowTargetOnly ? enrollments.DisableTracking() : null;
		var range = await reports.RangeAsync(input.AcademicYearId, input.StartDate, input.EndDate);
		var assignedDivisions = input.AssignedClassesOnly
			? (await assignments.AssignedClassesAsync(input.AcademicYearId)).Select(item => item.DivisionId).ToArray()
			: null;
		var (query, authorizedPaths) = await ReadCohortAsync(input, range, assignedDivisions, cancellationToken);
		var ordered = query.OrderBy(e => e.RollNumber).ThenBy(e => e.Id);
		if (input.BelowTargetOnly)
			return await ReadBelowTargetPageAsync(input, range, ordered, authorizedPaths, cancellationToken);

		var count = await AsyncExecuter.CountAsync(query, cancellationToken);
		var members = await AsyncExecuter.ToListAsync(ordered.Skip(input.SkipCount).Take(input.MaxResultCount), cancellationToken);
		return new() { TotalCount = count, Rows = await BuildRowsAsync(input.AcademicYearId, range.Start, range.End, members,
			input.StandardId, input.DivisionId, includeDaily: false, allowedPaths: authorizedPaths) };
	}

	internal async Task<AttendanceReportTrend> ReadTrendAsync(AttendanceRegisterInput input, Guid[] assignedDivisions,
		CancellationToken cancellationToken = default)
	{
		using var enrollmentTracking = enrollments.DisableTracking();
		var range = await reports.RangeAsync(input.AcademicYearId, input.StartDate, input.EndDate);
		var trend = new AttendanceReportTrend();
		if (assignedDivisions.Length == 0) return trend;
		var (candidates, authorizedPaths) = await ReadCohortAsync(input, range, assignedDivisions, cancellationToken);
		var ordered = candidates.OrderBy(e => e.RollNumber).ThenBy(e => e.Id);
		const int batchSize = 100;
		for (var offset = 0; ; offset += batchSize)
		{
			var members = await AsyncExecuter.ToListAsync(ordered.Skip(offset).Take(batchSize), cancellationToken);
			if (members.Count == 0) break;
			var rows = await BuildRowsAsync(input.AcademicYearId, range.Start, range.End, members, input.StandardId, input.DivisionId,
				includeDaily: true, allowedPaths: authorizedPaths);
			trend.Add(rows);
			if (members.Count < batchSize) break;
		}
		return trend;
	}

	private async Task<(IQueryable<StudentEnrollment> Members, HashSet<(Guid Standard, Guid Division)> Paths)> ReadCohortAsync(
		AttendanceRegisterInput input, (DateTime Start, DateTime End) range, Guid[]? assignedDivisions, CancellationToken cancellationToken)
	{
		var scopedMembers = await enrollmentScopes.GetQueryableAsync();
		var selectedDivisions = (await divisions.GetQueryableAsync()).Where(d => d.TenantId == CurrentTenant.Id &&
			d.Standard.TenantId == CurrentTenant.Id && d.Standard.EducationMediumStage.TenantId == CurrentTenant.Id &&
			d.Standard.EducationMediumStage.EducationMedium.TenantId == CurrentTenant.Id &&
			d.Standard.EducationMediumStage.EducationMedium.EducationBoard.TenantId == CurrentTenant.Id &&
			d.Standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == input.AcademicYearId &&
			(!input.BoardId.HasValue || d.Standard.EducationMediumStage.EducationMedium.EducationBoardId == input.BoardId) &&
			(!input.EducationMediumId.HasValue || d.Standard.EducationMediumStage.EducationMediumId == input.EducationMediumId) &&
			(!input.StandardId.HasValue || d.StandardId == input.StandardId) && (!input.DivisionId.HasValue || d.Id == input.DivisionId));
		if (assignedDivisions != null)
			selectedDivisions = selectedDivisions.Where(d => Enumerable.Contains(assignedDivisions, d.Id));
		var scopedDays = (await scope.ApplyCurrentUserAttendanceDayScopeAsync(await days.GetQueryableAsync())).Where(d =>
			d.TenantId == CurrentTenant.Id && d.AcademicYearId == input.AcademicYearId &&
			selectedDivisions.Any(division => division.Id == d.DivisionId));
		var historicIds = from entry in await entries.GetQueryableAsync() join day in scopedDays on entry.AttendanceDayId equals day.Id
			where day.Date >= range.Start && day.Date <= range.End select entry.EnrollmentId;
		var authorizedDivisions = await scope.ApplyCurrentUserDivisionScopeAsync(selectedDivisions, input.AcademicYearId);
		var authorizedPaths = (await AsyncExecuter.ToListAsync(authorizedDivisions.Select(d => new { d.StandardId, DivisionId = d.Id }), cancellationToken))
			.Select(d => (d.StandardId, d.DivisionId)).ToHashSet();
		var historicalCandidates = await AsyncExecuter.ToListAsync((await enrollments.GetQueryableAsync()).Where(e =>
			e.TenantId == CurrentTenant.Id && e.AcademicYearId == input.AcademicYearId &&
			authorizedDivisions.Any(d => e.AttendancePlacementHistoryJson.Contains(d.Id.ToString().ToLower()))), cancellationToken);
		// Filter dated paths before counting/paging; an old division outside this range must not create an empty page.
		var historicalEnrollmentIds = historicalCandidates.Where(e => e.AttendancePlacementsBetween(range.Start, range.End)
			.Any(p => p.StandardId.HasValue && p.DivisionId.HasValue && authorizedPaths.Contains((p.StandardId.Value, p.DivisionId.Value))))
			.Select(e => e.Id).ToArray();
		var query = (await enrollments.GetQueryableAsync()).Where(e => e.TenantId == CurrentTenant.Id && e.AcademicYearId == input.AcademicYearId &&
			(scopedMembers.Any(m => m.Id == e.Id) && authorizedDivisions.Any(d => d.Id == e.DivisionId) ||
			 historicIds.Any(id => id == e.Id) || Enumerable.Contains(historicalEnrollmentIds, e.Id)));
		return (query, authorizedPaths);
	}

	private async Task<AttendanceRegisterDto> ReadBelowTargetPageAsync(AttendanceRegisterInput input, (DateTime Start, DateTime End) range,
		IOrderedQueryable<StudentEnrollment> candidates, IReadOnlySet<(Guid Standard, Guid Division)> authorizedPaths, CancellationToken cancellationToken)
	{
		const int batchSize = 100;
		var result = new AttendanceRegisterDto();
		for (var offset = 0; ; offset += batchSize)
		{
			var members = await AsyncExecuter.ToListAsync(candidates.Skip(offset).Take(batchSize), cancellationToken);
			if (members.Count == 0) return result;

			var rows = await BuildRowsAsync(input.AcademicYearId, range.Start, range.End, members, input.StandardId, input.DivisionId,
				allowedPaths: authorizedPaths);
			var matches = rows.Where(QualifiesBelowTarget).ToDictionary(row => row.EnrollmentId);
			foreach (var member in members)
			{
				if (!matches.TryGetValue(member.Id, out var row)) continue;
				if (result.TotalCount >= input.SkipCount && result.Rows.Count < input.MaxResultCount)
					result.Rows.Add(row);
				result.TotalCount++;
			}

			if (members.Count < batchSize) return result;
		}
	}

	internal static bool QualifiesBelowTarget(AttendanceSummaryDto row) =>
		!row.IsProvisional && row.MissingDays == 0 && row.Percentage.HasValue && row.IsBelowThreshold;

	public async Task<List<AttendanceSummaryDto>> BuildRowsAsync(Guid yearId, DateTime start, DateTime end, IReadOnlyCollection<StudentEnrollment> members,
		Guid? standardId = null, Guid? divisionId = null, bool includeDaily = false, IReadOnlySet<(Guid Standard, Guid Division)>? allowedPaths = null)
	{
		var paths = new Dictionary<(Guid Standard, Guid Division), HashSet<Guid>>();
		void Add(Guid? standard, Guid? division, Guid enrollmentId)
		{
			if (!standard.HasValue || !division.HasValue || standardId.HasValue && standard != standardId || divisionId.HasValue && division != divisionId) return;
			if (allowedPaths != null && !allowedPaths.Contains((standard.Value, division.Value))) return;
			var path = (standard.Value, division.Value);
			if (!paths.TryGetValue(path, out var cohort)) paths[path] = cohort = [];
			cohort.Add(enrollmentId);
		}
		foreach (var member in members)
		{
			Add(member.StandardId, member.DivisionId, member.Id);
			foreach (var placement in member.AttendancePlacementsBetween(start, end))
				Add(placement.StandardId, placement.DivisionId, member.Id);
		}
		var memberIds = members.Select(e => (Guid?)e.Id).ToArray();
		var scopedDays = await scope.ApplyCurrentUserAttendanceDayScopeAsync(await days.GetQueryableAsync());
		var historicPaths = await AsyncExecuter.ToListAsync(from entry in await entries.GetQueryableAsync()
			join day in scopedDays on entry.AttendanceDayId equals day.Id
			where day.TenantId == CurrentTenant.Id && day.AcademicYearId == yearId && day.Date >= start && day.Date <= end && Enumerable.Contains(memberIds, entry.EnrollmentId)
			select new { entry.EnrollmentId, day.StandardId, day.DivisionId });
		foreach (var path in historicPaths) Add(path.StandardId, path.DivisionId, path.EnrollmentId!.Value);
		var batch = await reports.BuildManyAsync(yearId, start, end, paths.Select(path => new AttendanceReportSliceRequest(
			path.Key.Standard, path.Key.Division, members.Where(member => path.Value.Contains(member.Id)).ToList())).ToList(), includeDaily: true);
		var slices = batch.Slices.SelectMany(slice => slice.Rows);
		var partial = batch.PartialEnrollmentIds;
		return slices.GroupBy(s => s.EnrollmentId).Select(group =>
		{
			var row = group.First();
			var daily = group.SelectMany(s => s.Daily).GroupBy(d => d.Date).Select(g => g.Count(d => d.Recorded) > 1
				? new AttendanceSummaryDayDto { Date = g.Key, Status = AttendanceStatus.Pending, Expected = g.Any(d => d.Expected), IsProvisional = true,
					ExclusionReason = "Conflicting historical attendance records require review" }
				: g.FirstOrDefault(d => d.Recorded) ?? g.FirstOrDefault(d => d.Expected) ?? g.First()).OrderBy(d => d.Date).ToList();
			AttendanceReportService.ApplyCalculation(row, daily); row.IsProvisional |= partial.Contains(row.EnrollmentId);
			row.Daily = includeDaily ? daily : []; return row;
		}).ToList();
	}
}
