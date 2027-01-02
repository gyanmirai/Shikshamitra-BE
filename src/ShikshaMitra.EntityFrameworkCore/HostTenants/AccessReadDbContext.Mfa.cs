using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.HostTenants;

public partial class AccessReadDbContext
{
	private static readonly string[] PrivilegedRoles =
		["ADMIN", "SUPER-ADMIN", "IT ADMINISTRATOR", "HR MANAGER", "FINANCE OFFICER", "HR", "FINANCE", "ACCOUNTANT"];

	private static void ConfigureMembership(ModelBuilder builder)
	{
		void Map<T>(string suffix) where T : class =>
			builder.Entity<T>().HasNoKey().ToView(AbpIdentityDbProperties.DbTablePrefix + suffix, AbpIdentityDbProperties.DbSchema);
		Map<Role>("Roles");
		Map<Membership>("UserRoles");
		Map<UnitMember>("UserOrganizationUnits");
		Map<UnitRole>("OrganizationUnitRoles");
		builder.Entity<Grant>().HasNoKey().ToView("AbpPermissionGrants");
	}

	public sealed record LoginState(bool Active, bool Enrolled, string? Stamp, bool Privileged);

	// Only unenrolled accounts need a privilege decision. A stale enrollment hint
	// must fall back to the full live check, including indirect memberships.
	public async Task<LoginState?> GetEnrolledOrCurrentLoginStateAsync(Guid id, Guid? school, CancellationToken cancellationToken)
	{
		var enrolled = await Set<AccountState>()
			.Where(a => a.Id == id && a.TenantId == school && a.TwoFactorEnabled)
			.Select(a => new LoginState(a.IsActive && !a.IsDeleted, true, a.SecurityStamp, false))
			.SingleOrDefaultAsync(cancellationToken);
		return enrolled ?? await GetLoginStateAsync(id, school, cancellationToken);
	}

	public Task<LoginState?> GetLoginStateAsync(Guid id, Guid? school, CancellationToken cancellationToken)
	{
		var units = Set<UnitMember>().Where(m => m.TenantId == school && m.UserId == id)
			.Select(m => m.OrganizationUnitId);
		var memberships = Set<Membership>().Where(m => m.TenantId == school && m.UserId == id).Select(m => m.RoleId)
			.Concat(Set<UnitRole>().Where(r => r.TenantId == school && units.Contains(r.OrganizationUnitId)).Select(r => r.RoleId));
		var roles = Set<Role>().Where(r => r.TenantId == school && memberships.Contains(r.Id));
		var key = id.ToString();
		var grants = Set<Grant>().Where(g => g.TenantId == school &&
			((g.ProviderName == "U" && g.ProviderKey == key) ||
			 (g.ProviderName == "R" && roles.Any(r => r.Name == g.ProviderKey))) &&
			(g.Name.StartsWith("HR.") || g.Name.StartsWith("Finance.") || g.Name.StartsWith("Security.") ||
			 g.Name.StartsWith("ShikshaMitra.UserScope.") || g.Name.StartsWith("AbpIdentity.") ||
			 g.Name.StartsWith("ShikshaMitra.Module.HR.") || g.Name == "ShikshaMitra.Module.HR" ||
			 g.Name.StartsWith("ShikshaMitra.Module.Finance.") || g.Name == "ShikshaMitra.Module.Finance" ||
			 g.Name.StartsWith("ShikshaMitra.Module.Security.") || g.Name == "ShikshaMitra.Module.Security"));

		return Set<AccountState>().Where(a => a.Id == id && a.TenantId == school)
			.Select(a => new LoginState(a.IsActive && !a.IsDeleted, a.TwoFactorEnabled,
				a.SecurityStamp,
				!a.TwoFactorEnabled && (school == null || roles.Any(r => PrivilegedRoles.Contains(r.NormalizedName)) || grants.Any())))
			.SingleOrDefaultAsync(cancellationToken);
	}

	private sealed class Role : IMultiTenant
	{
		public Guid? TenantId { get; set; }
		public Guid Id { get; set; }
		public string Name { get; set; } = null!;
		public string NormalizedName { get; set; } = null!;
	}

	private sealed class Membership : IMultiTenant
	{
		public Guid? TenantId { get; set; }
		public Guid RoleId { get; set; }
		public Guid UserId { get; set; }
	}

	private sealed class UnitMember : IMultiTenant
	{
		public Guid? TenantId { get; set; }
		public Guid UserId { get; set; }
		public Guid OrganizationUnitId { get; set; }
	}

	private sealed class UnitRole : IMultiTenant
	{
		public Guid? TenantId { get; set; }
		public Guid RoleId { get; set; }
		public Guid OrganizationUnitId { get; set; }
	}

	private sealed class Grant : IMultiTenant
	{
		public Guid? TenantId { get; set; }
		public string Name { get; set; } = null!;
		public string ProviderKey { get; set; } = null!;
		public string ProviderName { get; set; } = null!;
	}
}
