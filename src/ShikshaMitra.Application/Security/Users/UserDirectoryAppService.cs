using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Dynamic.Core;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Security.Users;

[RemoteService(false)]
[Authorize]
[Authorize(IdentityPermissions.Users.Default)]
public class UserDirectoryAppService(
	IRepository<IdentityUser, Guid> users,
	IRepository<IdentityRole, Guid> roles,
	IUserScopeResolutionRepository memberships) : ShikshaMitraAppService, IUserDirectoryAppService
{
	public virtual async Task<PagedResultDto<UserDirectoryDto>> GetListAsync(GetUserDirectoryInput input)
	{
		await AuthorizationService.CheckAsync(IdentityPermissions.Users.Default);
		var tenantId = CurrentTenant.Id;
		var tenantRoles = (await roles.GetQueryableAsync()).Where(role => role.TenantId == tenantId);
		var excludedRoleIds = tenantRoles.Where(role => role.NormalizedName == "STUDENT" || role.NormalizedName == "PARENT")
			.Select(role => role.Id);
		var query = (await users.GetQueryableAsync()).Where(user => user.TenantId == tenantId &&
			!user.Roles.Any(membership => excludedRoleIds.Contains(membership.RoleId)));

		if (input.RoleId is Guid roleId)
		{
			var selectedRoleIds = tenantRoles.Where(role => role.Id == roleId).Select(role => role.Id);
			query = query.Where(user => user.Roles.Any(membership => selectedRoleIds.Contains(membership.RoleId)));
		}

		if (!string.IsNullOrWhiteSpace(input.Filter))
		{
			var filter = input.Filter;
			var normalized = filter.ToUpperInvariant();
			query = query.Where(user => user.NormalizedUserName.Contains(normalized) ||
				user.NormalizedEmail.Contains(normalized) ||
				(user.Name != null && user.Name.ToUpper().Contains(normalized)) ||
				(user.Surname != null && user.Surname.ToUpper().Contains(normalized)) ||
				(user.PhoneNumber != null && user.PhoneNumber.Contains(filter)));
		}

		var totalCount = await AsyncExecuter.LongCountAsync(query);
		var sorting = string.IsNullOrWhiteSpace(input.Sorting) ? "UserName,Id" : input.Sorting;
		var page = await AsyncExecuter.ToListAsync(query.OrderBy(sorting).PageBy(input.SkipCount, input.MaxResultCount)
			.Select(user => new UserDirectoryDto
			{
				Id = user.Id,
				UserName = user.UserName,
				Name = user.Name,
				Surname = user.Surname,
				Email = user.Email,
				PhoneNumber = user.PhoneNumber
			}));
		var roleNames = await memberships.GetRoleNamesByUserIdsAsync(page.Select(user => user.Id).ToArray());
		foreach (var user in page)
			user.RoleNames = roleNames.GetValueOrDefault(user.Id, []).Distinct(StringComparer.Ordinal)
				.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
		return new PagedResultDto<UserDirectoryDto>(totalCount, page);
	}
}
