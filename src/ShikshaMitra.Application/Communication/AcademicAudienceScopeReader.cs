using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Application.Groups;
using ShikshaMitra.Groups;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Communication;

public sealed class AcademicAudienceScopeReader(
	IRepository<EducationBoard, Guid> boards,
	IRepository<Student, Guid> students,
	IGroupRepository groups,
	StudentAudienceRules studentRules,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<AcademicAudienceScope> LoadAsync(Guid yearId, AcademicAudienceFilter filter)
	{
		var classId = filter.ClassId;
		var divisionId = filter.DivisionId;
		var placements = await LoadPlacementsAsync(yearId, filter);

		if (placements.Count == 0)
			return new AcademicAudienceScope(placements, [], [], []);

		var mediumIds = placements.Where(item => item.MediumId.HasValue)
			.Select(item => item.MediumId!.Value).Distinct().ToArray();
		var divisionIds = placements.Where(item => item.DivisionId.HasValue)
			.Select(item => item.DivisionId!.Value).ToHashSet();
		var selectedStudents = (await students.GetQueryableAsync()).Where(student =>
			student.AcademicYearId == yearId
			&& Enumerable.Contains(mediumIds, student.AcademicMediumId)
			&& (!classId.HasValue || student.StandardId == classId)
			&& (!divisionId.HasValue || student.DivisionId == divisionId));
		var studentRows = await queries.ToListAsync(selectedStudents.Select(student => new { student.Id, student.UserId }));
		var studentIds = studentRows.Select(student => student.Id).ToHashSet();
		var userIds = studentRows.Where(student => student.UserId.HasValue)
			.Select(student => student.UserId!.Value).ToHashSet();
		var groupIds = new HashSet<Guid>();
		foreach (var group in await groups.GetListWithDetailsAsync(yearId))
		{
			var hasDirectMatch = group.Members.Any(member =>
				member.MemberType == GroupMemberType.Student && studentIds.Contains(member.MemberId));
			if (hasDirectMatch || group.RuleBasedDivisionIds.Any(divisionIds.Contains))
			{
				groupIds.Add(group.Id);
				continue;
			}

			// Rule-only audiences can reach students in the selected placement without explicit divisions.
			if (group.RuleBasedDivisionIds.Count > 0 || studentIds.Count == 0) continue;
			var rules = group.GetRuleBasedStudentRules().Select(rule => new StudentRuleDto
			{
				Field = rule.Field,
				Operator = rule.Operator,
				Conjunction = rule.Conjunction,
				Value = rule.Value,
			}).ToList();
			if (rules.Count > 0 &&
				await queries.AnyAsync(await studentRules.ApplyAsync(selectedStudents, yearId, rules)))
				groupIds.Add(group.Id);
		}

		return new AcademicAudienceScope(placements, studentIds, userIds, groupIds);
	}
	internal async Task<List<AcademicAudiencePlacement>> LoadPlacementsAsync(Guid yearId, AcademicAudienceFilter filter)
	{
		var boardId = filter.BoardId;
		var mediumId = filter.MediumId;
		var classId = filter.ClassId;
		var divisionId = filter.DivisionId;
		var yearBoards = (await boards.GetQueryableAsync())
			.Where(board => board.AcademicYearId == yearId && (!boardId.HasValue || board.Id == boardId));
		return await queries.ToListAsync(
			from board in yearBoards
			from medium in board.EducationMediums.DefaultIfEmpty()
			from stage in medium.EducationMediumStages.DefaultIfEmpty()
			from standard in stage.Standards.DefaultIfEmpty()
			from division in standard.Divisions.DefaultIfEmpty()
			where (!mediumId.HasValue || medium.Id == mediumId)
				&& (!classId.HasValue || standard.Id == classId)
				&& (!divisionId.HasValue || division.Id == divisionId)
			select new AcademicAudiencePlacement(board.Id, (Guid?)medium.Id, (Guid?)stage.Id,
				(Guid?)standard.Id, (Guid?)division.Id));

	}
}

internal sealed record AcademicAudiencePlacement(
	Guid BoardId, Guid? MediumId, Guid? OrganizationId, Guid? ClassId, Guid? DivisionId);

internal sealed record AcademicAudienceScope(
	List<AcademicAudiencePlacement> Placements, HashSet<Guid> StudentIds,
	HashSet<Guid> StudentUserIds, HashSet<Guid> GroupIds)
{
	internal bool MatchesAutoAudience(AnnouncementAutoAudienceDto audience) =>
		audience.Roles.Count > 0 && Placements.Any(placement =>
			Matches(audience.BoardIds, placement.BoardId)
			&& Matches(audience.MediumIds, placement.MediumId)
			&& Matches(audience.OrganizationIds, placement.OrganizationId)
			&& Matches(audience.ClassIds, placement.ClassId)
			&& Matches(audience.DivisionIds, placement.DivisionId));

	internal bool MatchesAnnouncement(CommunicationAudienceDefinitionDto audience, Guid? legacyMediumId)
	{
		if (audience.AutoGroup is { } auto) return MatchesAutoAudience(auto);
		if (audience.GroupIds.Any(GroupIds.Contains)
			|| audience.StudentIds.Any(StudentIds.Contains)
			|| audience.UserIds.Any(StudentUserIds.Contains))
			return true;

		var hasPlacement = audience.OrganizationIds.Count + audience.ClassIds.Count + audience.DivisionIds.Count > 0;
		return Placements.Any(placement => hasPlacement
			? Matches(audience.OrganizationIds, placement.OrganizationId)
				&& Matches(audience.ClassIds, placement.ClassId)
				&& Matches(audience.DivisionIds, placement.DivisionId)
			: legacyMediumId.HasValue && placement.MediumId == legacyMediumId
				&& audience.GroupIds.Count == 0 && audience.StudentIds.Count == 0 && audience.UserIds.Count == 0);
	}

	internal bool MatchesInvitee(SchoolScheduleInvitee invitee) =>
		SchoolScheduleAccounts.Associations(invitee).Any(link => StudentIds.Contains(link.StudentId))
		|| invitee.UserId is { } userId && StudentUserIds.Contains(userId);

	private static bool Matches(List<Guid> ids, Guid? id) =>
		ids.Count == 0 || (id.HasValue && ids.Contains(id.Value));
}
