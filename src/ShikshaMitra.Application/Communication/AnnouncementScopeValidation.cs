using System;
using System.Linq;

namespace ShikshaMitra.Communication;

internal static class AnnouncementScopeValidation
{
	internal static string? GetIssue(AnnouncementAutoAudienceDto scope)
	{
		if (scope.Roles == null || scope.StaffRoleIds == null || scope.BoardIds == null || scope.MediumIds == null ||
			scope.OrganizationIds == null || scope.ClassIds == null || scope.DivisionIds == null)
			return "Provide valid recipient types and academic filters.";

		var roles = scope.Roles;
		var boards = scope.BoardIds;
		var mediums = scope.MediumIds;
		var organizations = scope.OrganizationIds;
		var classes = scope.ClassIds;
		var divisions = scope.DivisionIds;

		if (roles.Any(role => role is not ("Parents" or "Staff" or "Students"))
			|| scope.StaffType is not ("All" or "Teaching" or "NonTeaching"))
			return "Select a valid recipient type and staff type.";

		if (!roles.Contains("Staff") && scope.StaffType != "All")
			return "Select Staff before choosing a staff type.";

		if (scope.StaffRoleIds.Contains(Guid.Empty))
			return "Select valid staff roles.";

		if (!roles.Contains("Staff") && scope.StaffRoleIds.Count > 0)
			return "Select Staff before choosing staff roles.";

		if (boards.Concat(mediums).Concat(organizations).Concat(classes).Concat(divisions).Contains(Guid.Empty))
			return "Select valid academic filters.";

		if (roles.Count == 0 && (boards.Count > 0 || mediums.Count > 0 || organizations.Count > 0 || classes.Count > 0 || divisions.Count > 0))
			return "Select at least one recipient type before setting the academic scope.";

		if (mediums.Count > 0 && boards.Distinct().Count() != 1)
			return "Select one board before choosing a medium.";

		if (organizations.Count > 0 && mediums.Distinct().Count() != 1)
			return "Select one medium before choosing an organization.";

		if ((classes.Count > 0 || divisions.Count > 0) && !roles.Contains("Parents") && !roles.Contains("Students"))
			return "Select Parents or Students before choosing a class or division.";

		if (classes.Count > 0 && organizations.Distinct().Count() != 1)
			return "Select one organization before choosing a class.";

		if (divisions.Count > 0 && classes.Distinct().Count() != 1)
			return "Select one class before choosing a division.";

		return null;
	}
}
