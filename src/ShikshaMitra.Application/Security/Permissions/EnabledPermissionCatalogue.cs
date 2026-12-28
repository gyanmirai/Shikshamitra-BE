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
		var candidates = new List<(PermissionGroupDefinition Group, List<PermissionDefinition> Permissions)>();
		var checks = new HashSet<PermissionDefinition>();
		foreach (var group in groups)
		{
			var permissions = new List<PermissionDefinition>();
			foreach (var permission in group.GetPermissionsWithChildren())
			{
				if (!permission.MultiTenancySide.HasFlag(side)) continue;
				permissions.Add(permission);
				// A previous visit already collected that definition's enabled ancestors for this batch.
				for (var current = permission; current != null && current.IsEnabled; current = current.Parent)
					if (!checks.Add(current)) break;
			}
			if (permissions.Count != 0) candidates.Add((group, permissions));
		}

		var states = await checker.IsEnabledAsync(checks.ToArray());
		bool Disabled(PermissionDefinition permission)
		{
			for (var current = permission; current != null; current = current.Parent)
				if (!current.IsEnabled || !states[current]) return true;
			return false;
		}
		foreach (var group in candidates) group.Permissions.RemoveAll(Disabled);
		candidates.RemoveAll(group => group.Permissions.Count == 0);
		return candidates;
	}
}
