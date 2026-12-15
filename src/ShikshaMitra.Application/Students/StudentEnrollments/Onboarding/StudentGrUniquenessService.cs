using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

[RemoteService(false)]
public class StudentGrUniquenessService(
	IRepository<StudentGrUniquenessPolicy, Guid> policies,
	IRepository<EducationBoard, Guid> boards,
	IRepository<EducationMedium, Guid> mediums,
	IRepository<EducationMediumStage, Guid> sections,
	IStudentRepository students,
	IRepository<StudentIdentifierAllocation, Guid> allocations,
	IStudentGrUniquenessLock scopeLock,
	IDataFilter<ISoftDelete> softDelete) : ApplicationService
{
	internal Task LockAsync() => scopeLock.AcquireAsync(CurrentTenant.Id);

	internal async Task<GrCollisionReadContext> CreateReadAsync(Guid? boardId, Guid? sectionId)
	{
		if (!boardId.HasValue) return new();
		using var includeHistorical = softDelete.Disable();
		var board = await boards.FindAsync(boardId.Value, includeDetails: false);
		if (board == null) return new();
		var boardKey = BoardKey(board);
		var policy = await policies.FindAsync(p => p.TenantId == CurrentTenant.Id && p.BoardKey == boardKey);
		if (policy == null) return new();

		var boardIds = await GetBoardIdsAsync(board, boardKey);
		if (policy.IsBoardWide || !sectionId.HasValue) return new(boardIds, null);
		var sectionNames = await GetSectionNamesAsync(boardIds, board.Type.ToString());
		if (!sectionNames.TryGetValue(sectionId.Value, out var section)) return new(boardIds, null);
		var sectionIds = sectionNames.Where(pair => pair.Value == section).Select(pair => pair.Key).ToArray();
		return new(boardIds, sectionIds, sectionNames.Keys.ToArray());
	}

	internal async Task<IReadOnlyList<GrScopeChange>> PreparePublishedScopesAsync(string json, string? previousJson)
	{
		var configuration = new OnboardingRuleConfiguration(json);
		var active = configuration.Rules("grNumber").Where(OnboardingRuleConfiguration.IsPublished)
			.Where(rule => OnboardingRuleConfiguration.Text(rule, "grUniquenessScope") != "").ToArray();
		if (active.Length == 0) return [];
		var previous = previousJson == null ? null : new OnboardingRuleConfiguration(previousJson);
		var previousIds = (previous?.Rules("grNumber") ?? [])
			.Where(OnboardingRuleConfiguration.IsPublished)
			.Select(rule => OnboardingRuleConfiguration.Text(rule, "id")).ToHashSet();
		var newlyPublished = active.Where(rule => !previousIds.Contains(OnboardingRuleConfiguration.Text(rule, "id"))).ToArray();
		if (newlyPublished.Length == 0) return [];

		await LockAsync();
		using var includeHistorical = softDelete.Disable();
		var boardIds = active.Select(BoardId).Distinct().ToArray();
		var scopedBoards = await boards.GetListAsync(board => Enumerable.Contains(boardIds, board.Id) && board.TenantId == CurrentTenant.Id);
		var boardsById = scopedBoards.ToDictionary(board => board.Id);
		var changes = newlyPublished.GroupBy(rule => BoardKey(boardsById[BoardId(rule)]));
		var pending = new List<GrScopeChange>();
		foreach (var change in changes)
		{
			var board = boardsById[BoardId(change.First())];
			var boardWide = OnboardingRuleConfiguration.Text(change.First(), "grUniquenessScope") == "board";
			var policy = await policies.FindAsync(p => p.TenantId == CurrentTenant.Id && p.BoardKey == change.Key);
			if (policy?.IsBoardWide != boardWide)
				await EnsureScopeHasNoDuplicatesAsync(board, change.Key, boardWide);
			if (active.Where(rule => BoardKey(boardsById[BoardId(rule)]) == change.Key)
				.Any(rule => (OnboardingRuleConfiguration.Text(rule, "grUniquenessScope") == "board") != boardWide))
				throw Conflict("Use one GR uniqueness scope for this board. Create a new version of the existing series to change its scope.");

			if (policy?.IsBoardWide != boardWide) pending.Add(new(policy, change.Key, boardWide));
		}
		return pending;
	}

	internal async Task StorePublishedScopesAsync(IReadOnlyList<GrScopeChange> changes)
	{
		foreach (var change in changes)
		{
			if (change.Policy == null)
				await policies.InsertAsync(new StudentGrUniquenessPolicy(GuidGenerator.Create(), CurrentTenant.Id, change.BoardKey, change.BoardWide));
			else
			{
				change.Policy.SetBoardWide(change.BoardWide);
				await policies.UpdateAsync(change.Policy);
			}
		}
	}

	private async Task EnsureScopeHasNoDuplicatesAsync(EducationBoard board, string boardKey, bool boardWide)
	{
		var boardIds = await GetBoardIdsAsync(board, boardKey);
		var sectionNames = await GetSectionNamesAsync(boardIds, board.Type.ToString());
		var roster = (await students.GetQueryableWithoutAutoIncludesAsync()).Where(s => s.TenantId == CurrentTenant.Id &&
			s.AcademicBoardId.HasValue && Enumerable.Contains(boardIds, s.AcademicBoardId.Value));
		var assigned = await AsyncExecuter.ToListAsync(roster.Where(s => s.GrNo != null || s.GrNumber != null)
			.Select(s => new { s.Id, s.AcademicMediumStageId, s.GrNo, s.GrNumber }));
		var reserved = await AsyncExecuter.ToListAsync(
			from allocation in await allocations.GetQueryableAsync()
			join student in roster on allocation.StudentId equals student.Id
			where allocation.TenantId == CurrentTenant.Id && allocation.IdentifierType == StudentIdentifierType.GrNumber
			select new { student.Id, student.AcademicMediumStageId, allocation.Value });

		string? Section(Guid? id) => id.HasValue ? sectionNames.GetValueOrDefault(id.Value) : null;
		var values = assigned.Select(s => (s.Id, Section: Section(s.AcademicMediumStageId), Number: s.GrNumber ?? s.GrNo!.Value.ToString()))
			.Concat(assigned.Where(s => s.GrNo.HasValue && s.GrNumber != null)
				.Select(s => (s.Id, Section: Section(s.AcademicMediumStageId), Number: s.GrNo!.Value.ToString())))
			.Concat(reserved.Select(s => (s.Id, Section: Section(s.AcademicMediumStageId), Number: s.Value)));
		foreach (var group in values.GroupBy(row => NormalizeNumber(row.Number)))
		{
			var conflict = group.GroupBy(row => boardWide ? "" : row.Section)
				.FirstOrDefault(rows => rows.Select(row => row.Id).Distinct().Skip(1).Any());
			var unknownSectionConflict = !boardWide && group.Any(row => row.Section == null) &&
				group.Select(row => row.Id).Distinct().Skip(1).Any();
			if (conflict == null && !unknownSectionConflict) continue;
			var names = string.Join(", ", (conflict?.AsEnumerable() ?? group).Select(row => row.Section ?? "section unavailable").Distinct());
			throw Conflict($"GR number {group.First().Number} is already used by different students ({names}). Review those records before publishing.");
		}
	}

	private async Task<Guid[]> GetBoardIdsAsync(EducationBoard board, string key)
	{
		var matchingType = await boards.GetListAsync(b => b.TenantId == CurrentTenant.Id && b.Type == board.Type);
		return matchingType.Where(b => BoardKey(b) == key).Select(b => b.Id).ToArray();
	}

	private async Task<Dictionary<Guid, string>> GetSectionNamesAsync(Guid[] boardIds, string boardType)
	{
		var mediumNames = await AsyncExecuter.ToListAsync((await mediums.GetQueryableAsync())
			.Where(m => m.TenantId == CurrentTenant.Id && Enumerable.Contains(boardIds, m.EducationBoardId))
			.Select(m => new { m.Id, m.Name }));
		var namesByMedium = mediumNames.ToDictionary(m => m.Id, m => m.Name);
		var mediumIds = namesByMedium.Keys.ToArray();
		var stageNames = await AsyncExecuter.ToListAsync((await sections.GetQueryableAsync())
			.Where(s => s.TenantId == CurrentTenant.Id && Enumerable.Contains(mediumIds, s.EducationMediumId))
			.Select(s => new { s.Id, s.EducationMediumId, s.Name }));
		return stageNames.ToDictionary(s => s.Id, s => SectionKey(s.Name, boardType, namesByMedium[s.EducationMediumId]));
	}

	internal static string NormalizeNumber(string value) => int.TryParse(value, out var number)
		? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : value;

	private static string SectionKey(string name, string boardType, string medium) =>
		OnboardingConfigurationManager.SchoolLevelName(name, boardType, medium).ToLowerInvariant();

	private static string BoardKey(EducationBoard board) => $"{(int)board.Type}:{board.CustomName?.Trim().ToLowerInvariant()}";
	private static Guid BoardId(JsonElement rule) => OnboardingRuleConfiguration.Ids(rule, "boardIds").Single();
	private static BusinessException Conflict(string reason) => new BusinessException(StudentOnboardingErrorCodes.GrScopeConflict).WithData("Reason", reason);
}

internal sealed record GrScopeChange(StudentGrUniquenessPolicy? Policy, string BoardKey, bool BoardWide);
