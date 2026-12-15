using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Authorization;
using Volo.Abp.PermissionManagement;

namespace ShikshaMitra.Security.Permissions;

public partial class ShikshaMitraPermissionAppService
{
	public override async Task<GetPermissionListResultDto> GetByGroupAsync(string groupName, string providerName, string providerKey)
	{
		var result = await GetAsync(providerName, providerKey);
		result.Groups = result.Groups.Where(group => string.Equals(group.Name, groupName, StringComparison.Ordinal)).ToList();
		return result;
	}

	// Resource permissions are outside the school's permission catalogue and scope model.
	public override Task<GetResourceProviderListResultDto> GetResourceProviderKeyLookupServicesAsync(string resourceName) =>
		throw new AbpAuthorizationException();

	public override Task<SearchProviderKeyListResultDto> SearchResourceProviderKeyAsync(string resourceName, string serviceName, string filter, int page) =>
		throw new AbpAuthorizationException();

	public override Task<GetResourcePermissionDefinitionListResultDto> GetResourceDefinitionsAsync(string resourceName) =>
		throw new AbpAuthorizationException();

	public override Task<GetResourcePermissionListResultDto> GetResourceAsync(string resourceName, string resourceKey) =>
		throw new AbpAuthorizationException();

	public override Task<GetResourcePermissionWithProviderListResultDto> GetResourceByProviderAsync(
		string resourceName, string resourceKey, string providerName, string providerKey) =>
		throw new AbpAuthorizationException();

	public override Task UpdateResourceAsync(string resourceName, string resourceKey, UpdateResourcePermissionsDto input) =>
		throw new AbpAuthorizationException();

	public override Task DeleteResourceAsync(string resourceName, string resourceKey, string providerName, string providerKey) =>
		throw new AbpAuthorizationException();
}
