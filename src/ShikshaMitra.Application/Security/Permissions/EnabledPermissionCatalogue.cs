using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SimpleStateChecking;

namespace ShikshaMitra.Security.Permissions;

internal static class EnabledPermissionCatalogue
{
	internal static bool GrantedByAdmin(bool admin, IEnumerable<string> providers) =>
		admin && (!providers.Any() || providers.Contains(RolePermissionValueProvider.ProviderName));

	internal static async Task<List<(PermissionGroupDefinition Group, List<PermissionDefinition> Permissions)>> ReadAsync(
		IPermissionDefinitionManager definitions, ISimpleStateCheckerManager<PermissionDefinition> checker, MultiTenancySides side)
	{
		var groups = await definitions.GetGroupsAsync();
		var candidates = groups.Select(group => (Group: group,
			Permissions: group.GetPermissionsWithChildren().Where(p => p.MultiTenancySide.HasFlag(side)).ToList())).ToList();
		var checks = new HashSet<PermissionDefinition>();
		foreach (var permission in candidates.SelectMany(group => group.Permissions))
		{
			for (var current = permission; current != null && current.IsEnabled; current = current.Parent)
				checks.Add(current);
		}
		var states = await checker.IsEnabledAsync(checks.ToArray());
		bool Enabled(PermissionDefinition permission)
		{
			for (var current = permission; current != null; current = current.Parent)
				if (!current.IsEnabled || !states[current]) return false;
			return true;
		}
		foreach (var group in candidates) group.Permissions.RemoveAll(permission => !Enabled(permission));
		candidates.RemoveAll(group => group.Permissions.Count == 0);
		return candidates;
	}
}
