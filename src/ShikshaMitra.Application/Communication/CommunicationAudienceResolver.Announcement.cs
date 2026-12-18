using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;

namespace ShikshaMitra.Communication;

public partial class CommunicationAudienceResolver
{
	private async Task<CommunicationAudienceResolutionResult> ResolveAnnouncementAutoGroupAsync(
		Guid campaignId, AnnouncementAutoAudienceDto auto, Guid? academicYearId, UserScopeContext? scope,
		bool includeEmailAudience)
	{
		var result = new CommunicationAudienceResolutionResult();
		if (!academicYearId.HasValue || scope == null)
		{
			result.BlockingIssues.Add("Select an academic year for the auto group.");
			return result;
		}

		if (AnnouncementScopeValidation.GetIssue(auto) is { } issue)
		{
			result.BlockingIssues.Add(issue);
			return result;
		}
		var roles = auto.Roles.Distinct().ToArray();
		if (roles.Length == 0)
		{
			result.BlockingIssues.Add("Select Parents, Staff, or Students.");
			return result;
		}

		var year = academicYearId.Value;
		var includesStudents = roles.Contains("Parents") || roles.Contains("Students");
		var includesStaff = roles.Contains("Staff");
		var boards = auto.BoardIds.Distinct().ToArray();
		var mediums = auto.MediumIds.Distinct().ToArray();
		var organizations = auto.OrganizationIds.Distinct().ToArray();
		var classes = auto.ClassIds.Distinct().ToArray();
		var divisions = auto.DivisionIds.Distinct().ToArray();
		var stageInfos = await _announcementOrganizationLookup.LoadStageInfosAsync(year);
		var boardStages = stageInfos.Where(stage => boards.Length == 0 || boards.Contains(stage.BoardId)).ToArray();
		var mediumStages = boardStages.Where(stage => mediums.Length == 0 || mediums.Contains(stage.MediumId)).ToArray();
		var selectedStages = mediumStages.Where(stage => organizations.Length == 0 || organizations.Contains(stage.Id)).Select(stage => stage.Id).ToArray();
		if (!await AreAnnouncementBoardAndMediumFiltersValidAsync(year, boards, mediums)
			|| organizations.Except(selectedStages).Any()
			|| !await AreAnnouncementClassFiltersValidAsync(selectedStages, classes, divisions))
		{
			result.HasInvalidAcademicScope = true;
			result.BlockingIssues.Add("Some academic filters do not belong to the selected year or scope.");
			return result;
		}

		// Staff selection expands to whole organizations, so a sender must cover each selected stage.
		if (includesStaff && !scope.HasAcademicYearWideScope(year) &&
			mediumStages.Where(stage => selectedStages.Contains(stage.Id)).Any(stage =>
				!scope.WildcardMediumBoardIds.Contains(stage.BoardId) &&
				!scope.WildcardMediumStageMediumIds.Contains(stage.MediumId) &&
				!scope.WildcardStandardMediumStageIds.Contains(stage.Id)))
		{
			result.BlockingIssues.Add("Staff announcements require access to every selected organization.");
			return result;
		}

		var recipients = new Dictionary<string, CommunicationRecipientSnapshot>(StringComparer.OrdinalIgnoreCase);
		if (includesStudents)
		{
			var students = await GetStudentAudienceQueryAsync(year, scope);
			if (boards.Length > 0)
				students = students.Where(student => student.AcademicBoardId.HasValue && Enumerable.Contains(boards, student.AcademicBoardId.Value));
			if (mediums.Length > 0)
				students = students.Where(student => Enumerable.Contains(mediums, student.AcademicMediumId));
			if (organizations.Length > 0)
				students = students.Where(student => student.AcademicMediumStageId.HasValue && Enumerable.Contains(organizations, student.AcademicMediumStageId.Value));
			if (classes.Length > 0)
				students = students.Where(student => student.StandardId.HasValue && Enumerable.Contains(classes, student.StandardId.Value));
			if (divisions.Length > 0)
				students = students.Where(student => student.DivisionId.HasValue && Enumerable.Contains(divisions, student.DivisionId.Value));

			var studentOptions = new CommunicationAudienceDefinitionDto
			{
				AutoGroup = auto,
				ParentsFirst = roles.Contains("Parents"),
				IncludeStudentsWhenEligible = roles.Contains("Students"),
				StudentIds = await _queries.ToListAsync(students.Select(student => student.Id))
			};
			result.FilterMatchedCount += studentOptions.StudentIds.Count;
			await AddStudentAudienceAsync(campaignId, recipients, studentOptions, result, [], year, scope, includeEmailAudience);
		}

		if (includesStaff)
		{
			var staffUsers = (await _announcementOrganizationResolver.GetUserIdsWithAnyStageAsync(selectedStages, year)).ToArray();
			var staff = (await _employees.GetQueryableAsync())
				.Where(employee => employee.UserId.HasValue && Enumerable.Contains(staffUsers, employee.UserId.Value)
					&& employee.EmployeeStatusType == EmployeeStatusType.Active);
			if (auto.StaffType != "All")
			{
				var group = auto.StaffType == "Teaching" ? EmployeeGroupType.Teaching : EmployeeGroupType.NonTeaching;
				staff = staff.Where(employee => employee.EmployeeGroup == group);
			}
			if (auto.StaffRoleIds.Count > 0)
			{
				var staffRoleIds = auto.StaffRoleIds.Distinct().ToArray();
				staff = staff.Where(employee => Enumerable.Contains(staffRoleIds, employee.RoleId));
			}
			var ids = await _queries.ToListAsync(staff.Select(employee => employee.Id));
			result.FilterMatchedCount += ids.Count;
			await AddEmployeesAsync(campaignId, recipients, ids, result);
		}

		result.Recipients = recipients.Values.ToList();
		return result;
	}

	private async Task<bool> AreAnnouncementBoardAndMediumFiltersValidAsync(Guid year, Guid[] boards, Guid[] mediums)
	{
		if (boards.Length == 0)
			return mediums.Length == 0;

		var boardQuery = await _announcementBoards.GetQueryableAsync();
		var boardCount = await _queries.CountAsync(boardQuery.Where(board =>
			board.AcademicYearId == year && Enumerable.Contains(boards, board.Id)));
		if (boardCount != boards.Length)
			return false;

		if (mediums.Length == 0)
			return true;

		var mediumQuery = await _announcementMediums.GetQueryableAsync();
		return await _queries.CountAsync(mediumQuery.Where(medium =>
			Enumerable.Contains(boards, medium.EducationBoardId) && Enumerable.Contains(mediums, medium.Id))) == mediums.Length;
	}

	private async Task<bool> AreAnnouncementClassFiltersValidAsync(Guid[] stages, Guid[] classes, Guid[] divisions)
	{
		if (classes.Length == 0)
			return divisions.Length == 0;

		var classQuery = await _announcementStandards.GetQueryableAsync();
		var matchedClasses = await _queries.CountAsync(classQuery.Where(item =>
			Enumerable.Contains(classes, item.Id) && Enumerable.Contains(stages, item.EducationMediumStageId)));
		if (matchedClasses != classes.Length)
			return false;

		if (divisions.Length == 0)
			return true;

		var divisionQuery = await _announcementDivisions.GetQueryableAsync();
		return await _queries.CountAsync(divisionQuery.Where(item =>
			Enumerable.Contains(divisions, item.Id) && Enumerable.Contains(classes, item.StandardId))) == divisions.Length;
	}
}
