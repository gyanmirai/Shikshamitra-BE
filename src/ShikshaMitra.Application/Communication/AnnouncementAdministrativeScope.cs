using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Application.Groups;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;

namespace ShikshaMitra.Communication;

/// <summary>Checks the saved announcement audience against the current administrative assignment.</summary>
public sealed class AnnouncementAdministrativeScope(
	AcademicAudienceScopeReader hierarchy,
	IStudentRepository students,
	IGroupRepository groups,
	GroupAppService groupService,
	EmployeeOrganizationScopeResolver employees,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<YearAccess> LoadAsync(Guid yearId, UserScopeContext scope)
	{
		var placements = await hierarchy.LoadPlacementsAsync(yearId, new AcademicAudienceFilter());
		return new YearAccess(yearId, scope, placements, students, groups, groupService, employees, queries);
	}

	internal sealed class YearAccess(Guid yearId, UserScopeContext scope,
		List<AcademicAudiencePlacement> placements, IStudentRepository students,
		IGroupRepository groups, GroupAppService groupService, EmployeeOrganizationScopeResolver employees,
		IAsyncQueryableExecuter queries)
	{
		private readonly Dictionary<(Guid GroupId, bool FullScope), bool> _groupAccess = new();
		private Dictionary<Guid, Group>? _yearGroups;
		private readonly Dictionary<Guid, GroupAudienceMembers> _groupMembers = new();

		private bool Covers(AcademicAudiencePlacement placement, int level) =>
			scope.WildcardMediumBoardIds.Contains(placement.BoardId) ||
			(level >= 2 && placement.MediumId is { } medium && scope.WildcardMediumStageMediumIds.Contains(medium)) ||
			(level >= 3 && placement.OrganizationId is { } organization && scope.WildcardStandardMediumStageIds.Contains(organization)) ||
			(level >= 4 && placement.ClassId is { } standard && scope.WildcardDivisionStandardIds.Contains(standard)) ||
			(level >= 5 && placement.DivisionId is { } division && scope.DivisionIds.Contains(division));

		private bool MatchesPlacement(List<Guid> boards, List<Guid> media, List<Guid> organizations,
			List<Guid> classes, List<Guid> divisions, bool requireFullScope)
		{
			var dimensions = new[] { boards, media, organizations, classes, divisions };
			var depth = Array.FindLastIndex(dimensions, ids => ids.Count > 0) + 1;
			if (depth == 0 && requireFullScope) return false;
			var matches = placements.Where(placement =>
				Matches(boards, placement.BoardId) && Matches(media, placement.MediumId) &&
				Matches(organizations, placement.OrganizationId) && Matches(classes, placement.ClassId) &&
				Matches(divisions, placement.DivisionId)).ToList();
			if (!requireFullScope) return matches.Any(placement => Covers(placement, 5));
			if (matches.Count == 0 || !matches.All(placement => Covers(placement, depth))) return false;

			// Every explicitly selected ID must exist on one of the matching hierarchy paths.
			return boards.All(id => matches.Any(row => row.BoardId == id)) &&
				media.All(id => matches.Any(row => row.MediumId == id)) &&
				organizations.All(id => matches.Any(row => row.OrganizationId == id)) &&
				classes.All(id => matches.Any(row => row.ClassId == id)) &&
				divisions.All(id => matches.Any(row => row.DivisionId == id));
		}

		internal async Task<bool> MatchesAudienceAsync(CommunicationAudienceDefinitionDto audience, Guid? legacyMediumId,
			bool requireFullScope = true)
		{
			if (scope.HasAcademicYearWideScope(yearId)) return true;
			if (audience.AutoGroup is { } auto)
			{
				return AnnouncementScopeValidation.GetIssue(auto) == null && auto.Roles.Count > 0 &&
					MatchesPlacement(auto.BoardIds, auto.MediumIds, auto.OrganizationIds, auto.ClassIds,
						auto.DivisionIds, requireFullScope);
			}

			var unsupported = audience.ExplicitRecipients.Count > 0 || audience.ParentGuardianIds.Count > 0 ||
				audience.EmployeeIds.Count > 0 || audience.Roles.Count > 0 || audience.Filters.Count > 0;
			if (requireFullScope && unsupported) return false;

			var evidence = new List<bool>();
			var hasPlacement = audience.OrganizationIds.Count > 0 ||
				audience.ClassIds.Count > 0 || audience.DivisionIds.Count > 0;
			if (hasPlacement)
				evidence.Add(MatchesPlacement([], [], audience.OrganizationIds, audience.ClassIds,
					audience.DivisionIds, requireFullScope));

			if (audience.StudentIds.Count > 0 || audience.UserIds.Count > 0)
				evidence.Add(await MatchesMembersAsync(audience.StudentIds, audience.UserIds, requireFullScope));

			foreach (var groupId in audience.GroupIds.Distinct())
				evidence.Add(await MatchesGroupAsync(groupId, requireFullScope));

			// Older records may identify their target only by medium. The explicit audience takes precedence.
			if (evidence.Count == 0 && !unsupported && legacyMediumId is { } medium)
				evidence.Add(MatchesPlacement([], [medium], [], [], [], requireFullScope));

			return evidence.Count > 0 && (requireFullScope ? evidence.All(match => match) : evidence.Any(match => match));
		}

		internal async Task<bool> MatchesGroupAsync(Guid groupId, bool requireFullScope = true)
		{
			if (scope.HasAcademicYearWideScope(yearId)) return true;
			var key = (groupId, requireFullScope);
			if (_groupAccess.TryGetValue(key, out var result)) return result;
			_yearGroups ??= (await groups.GetListWithDetailsAsync(yearId)).ToDictionary(group => group.Id);
			if (!_yearGroups.TryGetValue(groupId, out var group)) return false;
			var hasDivisions = group.RuleBasedDivisionIds.Count > 0;
			var matchesDivisions = hasDivisions &&
				MatchesPlacement([], [], [], [], group.RuleBasedDivisionIds, requireFullScope);
			if (hasDivisions && requireFullScope && !matchesDivisions) return false;
			if (!requireFullScope && matchesDivisions) return true;

			if (!_groupMembers.TryGetValue(groupId, out var members))
			{
				members = await groupService.ResolveAnnouncementGroupAudienceAsync(group);
				_groupMembers[groupId] = members;
			}
			var hasMembers = members.StudentIds.Count > 0 || members.EmployeeUserIds.Count > 0;
			result = (hasDivisions || hasMembers) &&
				await MatchesMembersAsync(members.StudentIds, members.EmployeeUserIds, requireFullScope);
			_groupAccess[key] = result;
			return result;
		}

		private async Task<bool> MatchesMembersAsync(IEnumerable<Guid> studentIds, IEnumerable<Guid> userIds, bool requireFullScope)
		{
			var selectedStudents = studentIds.Distinct().ToArray();
			var selectedUsers = userIds.Distinct().ToArray();
			if (selectedStudents.Length == 0 && selectedUsers.Length == 0) return requireFullScope;
			var studentQuery = (await students.GetQueryableWithoutAutoIncludesAsync())
				.Where(student => student.AcademicYearId == yearId &&
					(Enumerable.Contains(selectedStudents, student.Id) ||
						student.UserId.HasValue && Enumerable.Contains(selectedUsers, student.UserId.Value)));
			var rows = await queries.ToListAsync(studentQuery.Select(student => new
			{
				student.Id, student.UserId, student.AcademicBoardId, student.AcademicMediumId,
				student.AcademicMediumStageId, student.StandardId, student.DivisionId
			}));
			var studentMatches = rows.Select(student => Covers(new AcademicAudiencePlacement(student.AcademicBoardId ?? Guid.Empty,
				student.AcademicMediumId, student.AcademicMediumStageId, student.StandardId, student.DivisionId), 5)).ToList();
			if (requireFullScope && (selectedStudents.Except(rows.Select(student => student.Id)).Any() ||
				studentMatches.Any(match => !match))) return false;
			if (!requireFullScope && studentMatches.Any(match => match)) return true;

			var remainingUsers = selectedUsers.Except(rows.Where(student => student.UserId.HasValue)
				.Select(student => student.UserId!.Value)).ToArray();
			if (remainingUsers.Length == 0) return requireFullScope;
			var organizations = await employees.GetOrganizationsByUserIdsAsync(remainingUsers.Select(id => (Guid?)id), yearId);
			if (requireFullScope)
				return remainingUsers.All(id => organizations.TryGetValue(id, out var stages) && stages.Count > 0 &&
					stages.All(stage => placements.Any(placement => placement.OrganizationId == stage.Id && Covers(placement, 3))));

			return remainingUsers.Any(id => organizations.TryGetValue(id, out var stages) &&
				stages.Any(stage => placements.Any(placement => placement.OrganizationId == stage.Id && Covers(placement, 5))));
		}

		private static bool Matches(List<Guid> ids, Guid? value) =>
			ids.Count == 0 || value.HasValue && ids.Contains(value.Value);
	}
}
