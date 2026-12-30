using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.EntityFrameworkCore.Security;

public sealed class SchoolIdentityReader(
	IDbContextProvider<AuthenticationDbContext> contexts,
	ICurrentTenant tenant,
	IUnitOfWorkManager units) : ITransientDependency
{
	public sealed record AccountRole(string UserName, string? Name, string? Surname, string Email,
		bool EmailConfirmed, string? PhoneNumber, bool PhoneNumberConfirmed, string? Role, bool RequiresPrincipalFactory);

	public async Task<List<AccountRole>> ReadAsync(Guid userId, CancellationToken cancellationToken)
	{
		if (tenant.Id is not { } school) return [];

		// ABP has reserved the endpoint unit but has not begun it. Release this read before any fallback.
		using var read = units.Begin(requiresNew: true, isTransactional: false);
		var db = await contexts.GetDbContextAsync();
		var rows = await AccountRoles(db, school, userId).ToListAsync(cancellationToken);
		await read.CompleteAsync(cancellationToken);
		return rows;
	}

	internal static IQueryable<AccountRole> AccountRoles(AuthenticationDbContext db, Guid school, Guid userId)
	{
		var memberships = from link in db.Set<IdentityUserRole>()
			join role in db.Roles on link.RoleId equals role.Id
			where link.TenantId == school && link.UserId == userId && role.TenantId == school
			select new { link.UserId, role.Name, Custom = role.Claims.Any() };

		// A left join keeps the account visible even after the last direct role is removed.
		return from user in db.Users.AsNoTracking()
			where user.Id == userId && user.TenantId == school && user.IsActive && !user.IsDeleted
			join membership in memberships on user.Id equals membership.UserId into roles
			from role in roles.DefaultIfEmpty()
			select new AccountRole(user.UserName, user.Name, user.Surname, user.Email, user.EmailConfirmed,
				user.PhoneNumber, user.PhoneNumberConfirmed, role.Name,
				user.Claims.Any() || user.OrganizationUnits.Any() || (bool?)role.Custom == true);
	}
}
