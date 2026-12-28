using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

[RemoteService(false)]
public class StudentGrNumberAllocator(IRepository<StudentIdentifierSeries, Guid> seriesRepository,
	IRepository<StudentIdentifierAllocation, Guid> allocations, IStudentRepository students,
	IRepository<AcademicYear, Guid> years, IDataFilter<ISoftDelete> softDelete,
	StudentGrUniquenessService uniqueness) : ApplicationService, ITransientDependency
{
	internal Task LockAsync() => uniqueness.LockAsync();

	internal Task<GrCollisionReadContext> CreateReadAsync(Student student) =>
		uniqueness.CreateReadAsync(student.AcademicBoardId, student.AcademicMediumStageId);

	internal Task<GrCollisionReadContext> CreateReadAsync(Guid? boardId, Guid? sectionId) =>
		uniqueness.CreateReadAsync(boardId, sectionId);

	internal async Task<(long Sequence, string Value)> NextAvailableAsync(StudentIdentifierSeries series,
		Guid studentId, Guid? allocationId, GrCollisionReadContext read, DateTime now)
	{
		var candidate = series.Allocate(now);
		if (!await IsInUseAsync(candidate.Value, studentId, allocationId, read)) return candidate;
		// Dense ranges are checked in bounded groups. Consume only through the first free value.
		const int batchSize = 64;
		while (true)
		{
			series.EnsureAvailable(now);
			var start = series.NextSequence;
			var count = (int)Math.Min(batchSize, (series.MaximumSequence ?? long.MaxValue) - start + 1);
			var values = Enumerable.Range(0, count).Select(offset => series.FormatSequence(start + offset)).ToArray();
			var occupied = await ReadOccupiedCandidatesAsync(values, studentId, allocationId, read);
			foreach (var value in values)
			{
				candidate = series.Allocate(now);
				if (!occupied.Contains(value)) return candidate;
			}
		}
	}

	internal async Task<StudentIdentifierSeries?> GetSeriesAsync(OnboardingRuleConfiguration configuration,
		JsonElement? rule, Guid academicYearId, bool persist)
	{
		if (!rule.HasValue) return null;
		var value = rule.Value;
		var seriesId = GetSeriesId(configuration, value, academicYearId);
		var year = await years.GetAsync(academicYearId);
		var (prefix, suffix) = Format(value, year.Name);
		if (prefix.Trim().Length > 40 || suffix.Trim().Length > 40)
			throw OnboardingRuleConfiguration.Invalid("The rendered GR prefix and suffix must each fit within 40 characters.");
		var padding = (int)OnboardingRuleConfiguration.Number(value, "padding", 6);
		var start = OnboardingRuleConfiguration.Number(value, "startingNumber", 1);
		var maximum = OnboardingRuleConfiguration.Number(value, "maximumNumber");
		var name = OnboardingRuleConfiguration.Text(value, "name", "GR numbering rule");
		var series = await seriesRepository.FindAsync(seriesId);
		var next = Math.Max(series?.NextSequence ?? start, start);
		if (maximum > 0 && next > maximum)
			throw new BusinessException(StudentOnboardingErrorCodes.IdentifierSeriesUnavailable)
				.WithData("ReasonCode", "SeriesLimitReached")
				.WithData("MaximumNumber", maximum).WithData("NextSequence", next);
		var isNew = series == null;
		if (!persist && series != null)
			return new StudentIdentifierSeries(seriesId, CurrentTenant.Id, academicYearId, null,
				StudentIdentifierType.GrNumber, series.Code, name, prefix, suffix, padding,
				next, maximum > 0 ? maximum : null, DateTime.UnixEpoch, null);
		series ??= new StudentIdentifierSeries(seriesId, CurrentTenant.Id, academicYearId, null,
			StudentIdentifierType.GrNumber, $"RULE-{seriesId:N}", name, prefix, suffix, padding, start,
			maximum > 0 ? maximum : null, DateTime.UnixEpoch, null);
		series.ApplyRule(name, prefix, suffix, padding, start, maximum > 0 ? maximum : null);
		series.EnsureAvailable(DateTime.UtcNow);
		if (persist)
		{
			if (isNew) await seriesRepository.InsertAsync(series, false);
			else await seriesRepository.UpdateAsync(series, false);
		}
		return series;
	}

	internal Guid GetSeriesId(OnboardingRuleConfiguration configuration, JsonElement value, Guid academicYearId)
	{
		var scope = OnboardingRuleConfiguration.Text(value, "sequenceScope") == "academic-year" ||
			OnboardingRuleConfiguration.Text(value, "resetPolicy") == "academic-year" ? academicYearId.ToString("N") : "school";
		return GetSeriesId(GetRuleKey(configuration, value), scope);
	}

	internal static string GetRuleKey(OnboardingRuleConfiguration configuration, JsonElement value)
	{
		var ruleKey = OnboardingRuleConfiguration.Text(value, "id");
		var predecessor = OnboardingRuleConfiguration.Text(value, "previousVersionId");
		var visited = new HashSet<string> { ruleKey };
		while (!string.IsNullOrWhiteSpace(predecessor) && visited.Add(predecessor))
		{
			ruleKey = predecessor;
			var previous = configuration.Rules("grNumber").FirstOrDefault(r => OnboardingRuleConfiguration.Text(r, "id") == predecessor);
			predecessor = OnboardingRuleConfiguration.Text(previous, "previousVersionId");
		}
		return ruleKey;
	}

	internal Guid GetSeriesId(string ruleKey, string scope)
	{
		var key = $"{CurrentTenant.Id}:onboarding-gr:{ruleKey}:{scope}";
		return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
	}

	internal static (string Prefix, string Suffix) Format(JsonElement value, string yearName)
	{
		var yearShort = string.Join("-", Regex.Matches(yearName, @"\d{2,4}").Select(m => m.Value[^2..]));
		var pattern = OnboardingRuleConfiguration.GrNumberFormatPattern(value)
			.Replace("{YEAR_SHORT}", yearShort).Replace("{YEAR}", yearName);
		var parts = pattern.Split("{SEQUENCE}");
		if (parts.Length != 2 || parts.Any(p => p.Contains('{') || p.Contains('}')))
			throw OnboardingRuleConfiguration.Invalid("The GR format must contain one {SEQUENCE}; supported tokens are PREFIX, SUFFIX, YEAR and YEAR_SHORT.");
		return (parts[0], parts[1]);
	}

	internal async Task<bool> IsInUseAsync(string value, Guid studentId, Guid? allocationId, GrCollisionReadContext read)
	{
		// Keep historical assignments and reservations in their uniqueness scope.
		using var includeHistorical = softDelete.Disable();
		var numeric = int.TryParse(value, out var number) ? (int?)number : null;
		var (assigned, reserved) = await CollisionQueriesAsync(studentId, allocationId, read);
		if (await AsyncExecuter.AnyAsync(reserved.Where(a => a.Value == value)) ||
			await AsyncExecuter.AnyAsync(assigned.Where(s => s.GrNumber == value || numeric.HasValue && s.GrNo == numeric))) return true;
		if (!numeric.HasValue) return false;
		// Keep indexed exact checks. Parse numeric-equivalence metadata only once per allocation operation.
		read.ReservedNumbers ??= NumericValues(await AsyncExecuter.ToListAsync(reserved.Select(a => a.Value)));
		if (read.ReservedNumbers.Contains(numeric.Value)) return true;
		read.AssignedNumbers ??= NumericValues(await AsyncExecuter.ToListAsync(assigned.Where(s => s.GrNumber != null).Select(s => s.GrNumber)));
		return read.AssignedNumbers.Contains(numeric.Value);
	}

	private async Task<HashSet<string>> ReadOccupiedCandidatesAsync(string[] values, Guid studentId, Guid? allocationId, GrCollisionReadContext read)
	{
		using var includeHistorical = softDelete.Disable();
		var (assigned, reserved) = await CollisionQueriesAsync(studentId, allocationId, read);
		var numeric = NumericValues(values).ToArray();
		var occupied = (await AsyncExecuter.ToListAsync(reserved.Where(a => Enumerable.Contains(values, a.Value)).Select(a => a.Value)))
			.ToHashSet(StringComparer.Ordinal);
		var assignedMatches = await AsyncExecuter.ToListAsync(assigned.Where(s =>
			(s.GrNumber != null && Enumerable.Contains(values, s.GrNumber)) ||
			(s.GrNo.HasValue && Enumerable.Contains(numeric, s.GrNo.Value)))
			.Select(s => new { s.GrNumber, s.GrNo }));
		occupied.UnionWith(assignedMatches.Where(s => s.GrNumber != null).Select(s => s.GrNumber!));
		if (numeric.Length == 0) return occupied;
		read.ReservedNumbers ??= NumericValues(await AsyncExecuter.ToListAsync(reserved.Select(a => a.Value)));
		read.AssignedNumbers ??= NumericValues(await AsyncExecuter.ToListAsync(assigned.Where(s => s.GrNumber != null).Select(s => s.GrNumber)));
		var legacy = assignedMatches.Where(s => s.GrNo.HasValue).Select(s => s.GrNo!.Value).ToHashSet();
		foreach (var value in values)
			if (int.TryParse(value, out var number) && (legacy.Contains(number) || read.ReservedNumbers.Contains(number) || read.AssignedNumbers.Contains(number)))
				occupied.Add(value);
		return occupied;
	}

	private async Task<(IQueryable<Student> Assigned, IQueryable<StudentIdentifierAllocation> Reserved)> CollisionQueriesAsync(
		Guid studentId, Guid? allocationId, GrCollisionReadContext read)
	{
		var roster = (await students.GetQueryableWithoutAutoIncludesAsync()).Where(s => s.TenantId == CurrentTenant.Id);
		var inScope = roster;
		if (read.BoardIds is { } boardIds)
			inScope = inScope.Where(s => !s.AcademicBoardId.HasValue || Enumerable.Contains(boardIds, s.AcademicBoardId.Value));
		if (read.SectionIds is { } sectionIds && read.KnownSectionIds is { } knownSectionIds)
			inScope = inScope.Where(s => !s.AcademicBoardId.HasValue || !s.AcademicMediumStageId.HasValue ||
				Enumerable.Contains(sectionIds, s.AcademicMediumStageId.Value) || !Enumerable.Contains(knownSectionIds, s.AcademicMediumStageId.Value));
		var reserved = (await allocations.GetQueryableAsync()).Where(a => a.TenantId == CurrentTenant.Id &&
			a.Id != allocationId && (a.IdentifierType == StudentIdentifierType.GrNumber ||
				a.IdentifierType == StudentIdentifierType.AdmissionNumber && a.Status != StudentIdentifierAllocationStatus.Released));
		if (read.BoardIds != null)
			reserved = reserved.Where(a => a.IdentifierType == StudentIdentifierType.AdmissionNumber ||
				inScope.Any(s => s.Id == a.StudentId) || !roster.Any(s => s.Id == a.StudentId));
		var assigned = inScope.Where(s => s.Id != studentId);

		return (assigned, reserved);
	}

	private static HashSet<int> NumericValues(IEnumerable<string?> values)
	{
		var numbers = new HashSet<int>();
		foreach (var value in values)
			if (int.TryParse(value, out var number)) numbers.Add(number);
		return numbers;
	}
}

internal sealed class GrCollisionReadContext(Guid[]? boardIds = null, Guid[]? sectionIds = null, Guid[]? knownSectionIds = null)
{
	internal Guid[]? BoardIds { get; } = boardIds;
	internal Guid[]? SectionIds { get; } = sectionIds;
	internal Guid[]? KnownSectionIds { get; } = knownSectionIds;
	internal HashSet<int>? ReservedNumbers { get; set; }
	internal HashSet<int>? AssignedNumbers { get; set; }
}
