using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;

namespace ShikshaMitra.Students.Records;

/// <summary>Records authorization checks the current database identity, including older valid sessions.</summary>
[RemoteService(false)]
public class StudentRecordsActorService(IdentityUserManager users) : ApplicationService, ITransientDependency
{
	public Task<IdentityUser> EnsureActiveAsync() => ReadActorAsync(includeDetails: true);

	internal async Task<(IdentityUser User, List<string> Roles)> ReadIdentityAsync(bool includeDetails)
	{
		var user = await ReadActorAsync(includeDetails);
		var read = StudentProfileReadContext.Get(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		var roles = read == null ? await ReadRolesAsync() : await read.ReadAsync(nameof(ReadRolesAsync), ReadRolesAsync);
		return (user, roles);

		// Retain the identity store's direct and organization-unit memberships.
		async Task<List<string>> ReadRolesAsync() => (await users.GetRolesAsync(user)).ToList();
	}

	private Task<IdentityUser> ReadActorAsync(bool includeDetails)
	{
		var read = StudentProfileReadContext.Get(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		return read == null ? LoadActiveActorAsync(includeDetails) :
			read.ReadAsync(nameof(EnsureActiveAsync), () => LoadActiveActorAsync(includeDetails));
	}

	private async Task<IdentityUser> LoadActiveActorAsync(bool includeDetails)
	{
		if (!CurrentTenant.Id.HasValue || !CurrentUser.Id.HasValue) throw new AbpAuthorizationException();
		var user = includeDetails
			? await users.FindByIdAsync(CurrentUser.Id.Value.ToString())
			: await LazyServiceProvider.LazyGetRequiredService<IIdentityUserRepository>().FindAsync(CurrentUser.Id.Value, includeDetails: false);
		if (user == null || user.TenantId != CurrentTenant.Id || !user.IsActive) throw new AbpAuthorizationException();
		return user;
	}
}
