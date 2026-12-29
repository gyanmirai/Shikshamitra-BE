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
		using var enrollmentTracking = enrollments.DisableTracking();
		var range = await reports.RangeAsync(input.AcademicYearId, input.StartDate, input.EndDate);
		var (query, authorizedPaths) = await ReadCohortAsync(input, range, await GetAssignedDivisionsAsync(input), cancellationToken);
		var ordered = query.OrderBy(e => e.RollNumber).ThenBy(e => e.Id);
		if (input.BelowTargetOnly)
			return await ReadBelowTargetPageAsync(input, range, ordered, authorizedPaths, cancellationToken);

		var count = await AsyncExecuter.CountAsync(query, cancellationToken);
		var members = await AsyncExecuter.ToListAsync(ordered.Skip(input.SkipCount).Take(input.MaxResultCount), cancellationToken);
		return new() { TotalCount = count, Rows = await BuildRowsAsync(input.AcademicYearId, range.Start, range.End, members,
			input.StandardId, input.DivisionId, includeDaily: false, allowedPaths: authorizedPaths) };
	}

	internal async Task<AttendanceReportTrend> ReadTrendAsync(AttendanceRegisterInput input, Guid[] assignedDivisions,
		Action<IReadOnlyList<AttendanceDatedStrengthFact>>? readFacts = null, bool collectBelowTarget = false,
		CancellationToken cancellationToken = default)
	{
		using var enrollmentTracking = enrollments.DisableTracking();
		var range = await reports.RangeAsync(input.AcademicYearId, input.StartDate, input.EndDate);
		var trend = new AttendanceReportTrend(collectBelowTarget);
		if (assignedDivisions.Length == 0) return trend;
		var (candidates, authorizedPaths) = await ReadCohortAsync(input, range, assignedDivisions, cancellationToken);
		var ordered = candidates.OrderBy(e => e.RollNumber).ThenBy(e => e.Id);
		const int batchSize = 100;
		for (var offset = 0; ; offset += batchSize)
		{
			var members = await AsyncExecuter.ToListAsync(ordered.Skip(offset).Take(batchSize), cancellationToken);
			if (members.Count == 0) break;
			var batch = await ReadSlicesAsync(input.AcademicYearId, range.Start, range.End, members, input.StandardId,
				input.DivisionId, authorizedPaths, includeStrengthFacts: readFacts != null,
				includeUnresolvedStrengthFacts: readFacts != null, includeDailyWithStrengthFacts: readFacts != null);
			var rows = ConsolidateRows(batch, includeDaily: true);
			trend.Add(rows);
			if (readFacts != null) readFacts(batch.Slices.SelectMany(slice => slice.StrengthFacts!).ToList());
			if (members.Count < batchSize) break;
		}
		return trend;
	}

	private async Task<IQueryable<Division>> ReadSelectedDivisionsAsync(AttendanceRegisterInput input, Guid[]? assignedDivisions)
	{
		var criteria = (input as AttendanceReportRequest)?.Criteria;
		var boards = criteria?.BoardIds ?? [];
		var mediums = criteria?.MediumIds ?? [];
		var classes = criteria?.ClassIds ?? [];
		var selected = criteria?.DivisionIds ?? [];
		var selectedDivisions = (await divisions.GetQueryableAsync()).Where(d => d.TenantId == CurrentTenant.Id &&
			d.Standard.TenantId == CurrentTenant.Id && d.Standard.EducationMediumStage.TenantId == CurrentTenant.Id &&
			d.Standard.EducationMediumStage.EducationMedium.TenantId == CurrentTenant.Id &&
			d.Standard.EducationMediumStage.EducationMedium.EducationBoard.TenantId == CurrentTenant.Id &&
			d.Standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == input.AcademicYearId &&
			(!input.BoardId.HasValue || d.Standard.EducationMediumStage.EducationMedium.EducationBoardId == input.BoardId) &&
			(!input.EducationMediumId.HasValue || d.Standard.EducationMediumStage.EducationMediumId == input.EducationMediumId) &&
			(!input.StandardId.HasValue || d.StandardId == input.StandardId) && (!input.DivisionId.HasValue || d.Id == input.DivisionId) &&
			(boards.Length == 0 || Enumerable.Contains(boards, d.Standard.EducationMediumStage.EducationMedium.EducationBoardId)) &&
			(mediums.Length == 0 || Enumerable.Contains(mediums, d.Standard.EducationMediumStage.EducationMediumId)) &&
			(classes.Length == 0 || Enumerable.Contains(classes, d.StandardId)) && (selected.Length == 0 || Enumerable.Contains(selected, d.Id)));
		return assignedDivisions == null ? selectedDivisions : selectedDivisions.Where(d => Enumerable.Contains(assignedDivisions, d.Id));
	}

	private async Task<(IQueryable<StudentEnrollment> Members, HashSet<(Guid Standard, Guid Division)> Paths)> ReadCohortAsync(
		AttendanceRegisterInput input, (DateTime Start, DateTime End) range, Guid[]? assignedDivisions, CancellationToken cancellationToken)
	{
		var scopedMembers = await enrollmentScopes.GetQueryableAsync();
		var selectedDivisions = await ReadSelectedDivisionsAsync(input, assignedDivisions);
		var scopedDays = (await scope.ApplyCurrentUserAttendanceDayScopeAsync(await days.GetQueryableAsync())).Where(d =>
			d.TenantId == CurrentTenant.Id && d.AcademicYearId == input.AcademicYearId &&
			selectedDivisions.Any(division => division.Id == d.DivisionId));
		var historicIds = from entry in await entries.GetQueryableAsync() join day in scopedDays on entry.AttendanceDayId equals day.Id
			where day.Date >= range.Start && day.Date <= range.End select entry.EnrollmentId;
		var authorizedDivisions = await scope.ApplyCurrentUserDivisionScopeAsync(selectedDivisions, input.AcademicYearId);
		var authorizedPaths = (await AsyncExecuter.ToListAsync(authorizedDivisions.Select(d => new { d.StandardId, DivisionId = d.Id }), cancellationToken))
			.Select(d => (d.StandardId, d.DivisionId)).ToHashSet();
		var authorizedDivisionIds = authorizedPaths.Select(path => path.DivisionId).ToArray();
		var currentMembers = scopedMembers.Where(e => e.AcademicYearId == input.AcademicYearId &&
			e.DivisionId.HasValue && Enumerable.Contains(authorizedDivisionIds, e.DivisionId.Value));
		var yearEnrollments = (await enrollments.GetQueryableAsync()).Where(e => e.TenantId == CurrentTenant.Id && e.AcademicYearId == input.AcademicYearId);
		var historicalCandidates = new List<StudentEnrollment>();
		if (authorizedDivisionIds.Length > 0)
		{
			var candidates = yearEnrollments.Where(e => e.AttendancePlacementDivisionIds.Any(id => Enumerable.Contains(authorizedDivisionIds, id)) &&
				!currentMembers.Any(member => member.Id == e.Id));
			historicalCandidates = await AsyncExecuter.ToListAsync(candidates, cancellationToken);
		}
		// Filter dated paths before counting/paging; an old division outside this range must not create an empty page.
		var historicalEnrollmentIds = historicalCandidates.Where(e => e.AttendancePlacementsBetween(range.Start, range.End)
			.Any(p => p.StandardId.HasValue && p.DivisionId.HasValue && authorizedPaths.Contains((p.StandardId.Value, p.DivisionId.Value))))
			.Select(e => e.Id).ToArray();
		var query = yearEnrollments.Where(e => currentMembers.Any(member => member.Id == e.Id) ||
			historicIds.Any(id => id == e.Id) || Enumerable.Contains(historicalEnrollmentIds, e.Id));
		return (query, authorizedPaths);
	}

	internal async Task<HashSet<(Guid Standard, Guid Division)>> GetExportPathsAsync(AttendanceRegisterInput input)
	{
		var divisionsInScope = await ReadSelectedDivisionsAsync(input, await GetAssignedDivisionsAsync(input));
		var scoped = await scope.ApplyCurrentUserDivisionScopeAsync(divisionsInScope, input.AcademicYearId);
		var paths = await AsyncExecuter.ToListAsync(scoped.Select(d => new { d.StandardId, d.Id }));
		return paths.Select(d => (d.StandardId, d.Id)).ToHashSet();
	}

	internal async Task<List<AttendanceSummaryDto>> ReadExportRowsAsync(AttendanceRegisterInput input, int maxRows)
	{
		using var tracking = enrollments.DisableTracking();
		var range = await reports.RangeAsync(input.AcademicYearId, input.StartDate, input.EndDate);
		var (members, paths) = await ReadCohortAsync(input, range, await GetAssignedDivisionsAsync(input), CancellationToken.None);
		var ordered = members.OrderBy(e => e.RollNumber).ThenBy(e => e.Id);
		var result = new List<AttendanceSummaryDto>();
		const int batchSize = 100;
		for (var offset = 0; ; offset += batchSize)
		{
			var batch = await AsyncExecuter.ToListAsync(ordered.Skip(offset).Take(batchSize));
			if (batch.Count == 0) break;
			var rows = await BuildRowsAsync(input.AcademicYearId, range.Start, range.End, batch, input.StandardId, input.DivisionId,
				allowedPaths: paths);
			var byEnrollment = rows.Where(row => !input.BelowTargetOnly || QualifiesBelowTarget(row)).ToDictionary(row => row.EnrollmentId);
			foreach (var member in batch)
				if (byEnrollment.TryGetValue(member.Id, out var row)) result.Add(row);
			if (result.Count > maxRows) throw new BusinessException(AttendanceRegisterExportService.TooLarge);
			if (batch.Count < batchSize) break;
		}
		return result;
	}

	internal async Task EnsureExportSubjectsAsync(AttendanceRegisterInput input, Guid[] subjects, bool intersectAcademicYear = false)
	{
		var range = await reports.RangeAsync(input.AcademicYearId, input.StartDate, input.EndDate, intersectAcademicYear);
		var (members, _) = await ReadCohortAsync(input, range, await GetAssignedDivisionsAsync(input), CancellationToken.None);
		foreach (var batch in subjects.Chunk(1000))
			if (await AsyncExecuter.CountAsync(members.Where(e => Enumerable.Contains(batch, e.Id))) != batch.Length)
				throw new BusinessException(AttendanceRegisterExportService.AuthorityChanged);
	}

	internal async Task<IReadOnlyList<AttendanceDatedStrengthFact>> ReadDailyStrengthFactsAsync(AttendanceRegisterInput input)
	{
		var range = await reports.RangeAsync(input.AcademicYearId, input.StartDate, input.EndDate);
		var result = new List<AttendanceDatedStrengthFact>();
		await ReadStrengthBatchesAsync(input, range, null, batch =>
		{
			result.AddRange(batch);
			if (result.Count > 100_000) throw new BusinessException(AttendanceRegisterExportService.TooLarge);
			return Task.CompletedTask;
		});
		return result;
	}

	internal async Task ReadStrengthBatchesAsync(AttendanceRegisterInput input, (DateTime Start, DateTime End) range,
		IReadOnlyDictionary<Guid, AttendanceApplicabilityContext>? contexts, Func<IReadOnlyList<AttendanceDatedStrengthFact>, Task> readBatch,
		bool consolidateByEnrollmentDate = true)
	{
		using var tracking = enrollments.DisableTracking();
		var (members, paths) = await ReadCohortAsync(input, range, await GetAssignedDivisionsAsync(input), CancellationToken.None);
		if (contexts != null && (paths.Count != contexts.Count || paths.Any(path => !contexts.ContainsKey(path.Division))))
			throw new BusinessException(AttendanceRegisterExportService.AuthorityChanged);
		var ordered = members.OrderBy(member => member.Id);
		const int batchSize = 100;
		for (var offset = 0; ; offset += batchSize)
		{
			var batch = await AsyncExecuter.ToListAsync(ordered.Skip(offset).Take(batchSize));
			if (batch.Count == 0) break;
			var slices = await ReadSlicesAsync(input.AcademicYearId, range.Start, range.End, batch, input.StandardId, input.DivisionId, paths,
				includeStrengthFacts: true, strengthContexts: contexts, includeUnresolvedStrengthFacts: !consolidateByEnrollmentDate);
			var sourceFacts = slices.Slices.SelectMany(slice => slice.StrengthFacts!);
			if (!consolidateByEnrollmentDate)
			{
				var rawFacts = sourceFacts.ToList();
				if (rawFacts.Count > 0) await readBatch(rawFacts);
				if (batch.Count < batchSize) break;
				continue;
			}
			var facts = new List<AttendanceDatedStrengthFact>();
			foreach (var group in sourceFacts.Where(fact => fact.RegisterExpected).GroupBy(fact => (fact.EnrollmentId, fact.Date)))
			{
				var selected = group.OrderByDescending(fact => fact.Submitted).ThenByDescending(fact => fact.DatedPlacement)
					.ThenBy(fact => fact.DivisionId).First();
				// One enrollment contributes once per date, including when historical records exist in multiple divisions.
				facts.Add(group.Any(fact => fact.MarkConflict) || group.Count(fact => fact.Submitted) > 1
					? selected with { MarkConflict = true, Status = AttendanceStatus.Pending, ApprovedLeave = false, PresentCredit = 0, DenominatorCredit = 0 }
					: selected);
			}
			if (facts.Count > 0) await readBatch(facts);
			if (batch.Count < batchSize) break;
		}
	}

	private async Task<Guid[]?> GetAssignedDivisionsAsync(AttendanceRegisterInput input) => input.AssignedClassesOnly
		? (await assignments.AssignedClassesAsync(input.AcademicYearId)).Select(item => item.DivisionId).ToArray()
		: null;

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
		row.Percentage.HasValue && row.IsBelowThreshold;

	public async Task<List<AttendanceSummaryDto>> BuildRowsAsync(Guid yearId, DateTime start, DateTime end, IReadOnlyCollection<StudentEnrollment> members,
		Guid? standardId = null, Guid? divisionId = null, bool includeDaily = false, IReadOnlySet<(Guid Standard, Guid Division)>? allowedPaths = null,
		Student? knownStudent = null)
	{
		if (members.Count == 0) return [];
		AttendanceReportIdentity? knownIdentity = knownStudent == null ? null : new(knownStudent.Id, knownStudent.FirstName, knownStudent.MiddleName, knownStudent.LastName);
		var batch = await ReadSlicesAsync(yearId, start, end, members, standardId, divisionId, allowedPaths, knownIdentity: knownIdentity);
		return ConsolidateRows(batch, includeDaily);
	}

	private static List<AttendanceSummaryDto> ConsolidateRows(AttendanceReportBatch batch, bool includeDaily)
	{
		var slices = batch.Slices.SelectMany(slice => slice.Rows);
		var partial = batch.PartialEnrollmentIds;
		return slices.GroupBy(s => s.EnrollmentId).Select(group =>
		{
			var row = group.First();
			row.ReportDivisionIds = group.SelectMany(item => item.ReportDivisionIds).Distinct().ToArray();
			if (!group.Skip(1).Any())
			{
				row.IsProvisional |= partial.Contains(row.EnrollmentId);
				if (!includeDaily) row.Daily = [];
				return row;
			}
			var daily = group.SelectMany(s => s.Daily).GroupBy(d => d.Date).Select(g => g.Count(d => d.Recorded) > 1
				? new AttendanceSummaryDayDto { Date = g.Key, Status = AttendanceStatus.Pending, Expected = g.Any(d => d.Expected), IsProvisional = true,
					ExclusionReason = "Conflicting historical attendance records require review" }
				: g.FirstOrDefault(d => d.Recorded) ?? g.FirstOrDefault(d => d.Expected) ?? g.First()).OrderBy(d => d.Date).ToList();
			AttendanceReportService.ApplyCalculation(row, daily); row.IsProvisional |= partial.Contains(row.EnrollmentId);
			row.Daily = includeDaily ? daily : []; return row;
		}).ToList();
	}

	private async Task<AttendanceReportBatch> ReadSlicesAsync(Guid yearId, DateTime start, DateTime end,
		IReadOnlyCollection<StudentEnrollment> members, Guid? standardId, Guid? divisionId,
		IReadOnlySet<(Guid Standard, Guid Division)>? allowedPaths, bool includeStrengthFacts = false,
		IReadOnlyDictionary<Guid, AttendanceApplicabilityContext>? strengthContexts = null, AttendanceReportIdentity? knownIdentity = null,
		bool includeUnresolvedStrengthFacts = false, bool includeDailyWithStrengthFacts = false)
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
		var historicPathsQuery = from entry in await entries.GetQueryableAsync()
			join day in scopedDays on entry.AttendanceDayId equals day.Id
			where day.TenantId == CurrentTenant.Id && day.AcademicYearId == yearId && day.Date >= start && day.Date <= end && Enumerable.Contains(memberIds, entry.EnrollmentId)
			select new { entry.EnrollmentId, day.StandardId, day.DivisionId };
		if (standardId.HasValue) historicPathsQuery = historicPathsQuery.Where(path => path.StandardId == standardId);
		if (divisionId.HasValue) historicPathsQuery = historicPathsQuery.Where(path => path.DivisionId == divisionId);
		var historicPaths = await AsyncExecuter.ToListAsync(historicPathsQuery.Distinct());
		foreach (var path in historicPaths) Add(path.StandardId, path.DivisionId, path.EnrollmentId!.Value);
		return await reports.BuildManyAsync(yearId, start, end, paths.Select(path => new AttendanceReportSliceRequest(
			path.Key.Standard, path.Key.Division, members.Where(member => path.Value.Contains(member.Id)).ToList())).ToList(),
			includeDaily: !includeStrengthFacts || includeDailyWithStrengthFacts, includeStrengthFacts: includeStrengthFacts, strengthContexts: strengthContexts, knownIdentity: knownIdentity,
			includeUnresolvedStrengthFacts: includeUnresolvedStrengthFacts);
	}
}
