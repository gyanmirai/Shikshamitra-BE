using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Authorization;
using Volo.Abp.Users;

namespace ShikshaMitra.Security.UserScope;

internal static class AcademicScopeDelegation
{
	public static async Task<UserScopeContext> ResolveAsync(ICurrentUser actor, IUserScopeService scopes,
		IEnumerable<Guid>? targetIds = null, string? roleName = null)
	{
		if (actor.Id is not { } id) throw new AbpAuthorizationException();
		// Reporting access and scopes derived from classroom assignments are not delegable.
		var authority = await scopes.GetAssignedAcademicScopeAsync(id);
		if (!authority.IsAdmin && (targetIds?.Contains(id) == true || !string.IsNullOrWhiteSpace(roleName)))
			throw new AbpAuthorizationException();
		return authority;
	}

	public static void RequirePath(UserScopeContext authority, UserScopeAssignment assignment) =>
		RequirePath(authority, assignment.AcademicYearId, assignment.EducationBoardId, assignment.EducationMediumId,
			assignment.EducationMediumStageId, assignment.StandardId, assignment.DivisionId);

	public static void RequirePath(UserScopeContext authority, Guid? year, Guid? board, Guid? medium,
		Guid? stage, Guid? standard, Guid? division)
	{
		if (authority.HasAcademicYearWideScope(year)) return;
		if (year.HasValue &&
			((board.HasValue && authority.WildcardMediumBoardIds.Contains(board.Value)) ||
			 (medium.HasValue && authority.WildcardMediumStageMediumIds.Contains(medium.Value)) ||
			 (stage.HasValue && authority.WildcardStandardMediumStageIds.Contains(stage.Value)) ||
			 (standard.HasValue && authority.WildcardDivisionStandardIds.Contains(standard.Value)) ||
			 (division.HasValue && authority.DivisionIds.Contains(division.Value))))
			return;
		throw new AbpAuthorizationException("Select academic permissions within your assigned academic access.");
	}
}
