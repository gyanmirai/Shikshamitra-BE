using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HostTenants;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Threading;

namespace ShikshaMitra.EntityFrameworkCore.HostTenants;

public class EfCoreHostTenantQueryRepository(IDbContextProvider<ShikshaMitraDbContext> provider,
	IDbContextProvider<AccessReadDbContext> access, ICancellationTokenProvider cancellation)
	: IHostTenantQueryRepository, ITransientDependency
{
	public async Task<bool> IsActiveAsync(Guid id) => await (await access.GetDbContextAsync()).Tenants.AsNoTracking()
		.Where(x => x.Id == id).Select(x => EF.Property<bool>(x, HostTenantConsts.IsActiveProperty)).SingleOrDefaultAsync(cancellation.Token);

	internal sealed record SchoolRow(string Name, string NormalizedName, bool Active, string? Connection, string? Value);

	internal static IQueryable<SchoolRow> SchoolRoutes(AccessReadDbContext db, Guid id) =>
		from school in db.Tenants.AsNoTracking()
		where school.Id == id
		from route in school.ConnectionStrings.DefaultIfEmpty()
		select new SchoolRow(school.Name, school.NormalizedName,
			EF.Property<bool>(school, HostTenantConsts.IsActiveProperty), route.Name, route.Value);

	public async Task<TenantConfiguration?> FindConfigurationAsync(Guid id)
	{
		var db = await access.GetDbContextAsync();
		// A school on the default connection has no connection string rows.
		var rows = await SchoolRoutes(db, id).ToListAsync(cancellation.Token);

		if (rows.Count == 0) return null;
		var result = new TenantConfiguration(id, rows[0].Name, rows[0].NormalizedName) { IsActive = rows[0].Active };
		foreach (var row in rows)
			if (row.Connection != null) result.ConnectionStrings![row.Connection] = row.Value!;
		return result;
	}

	public async Task<(long Count, System.Collections.Generic.List<Tenant> Items)> GetPageAsync(
		string? filter, bool? isActive, string? sorting, int skip, int take)
	{
		// ABP hydrates mapped extra properties (status and institute name) when entities are tracked.
		var query = (await provider.GetDbContextAsync()).Tenants.AsTracking();
		if (!string.IsNullOrWhiteSpace(filter))
		{
			var search = filter.Trim().ToUpperInvariant();
			query = query.Where(x => x.Name.ToUpper().Contains(search) ||
				(EF.Property<string>(x, HostTenantConsts.InstituteNameProperty) ?? "").ToUpper().Contains(search));
		}
		if (isActive.HasValue) query = query.Where(x => EF.Property<bool>(x, HostTenantConsts.IsActiveProperty) == isActive.Value);
		var count = await query.LongCountAsync();
		var order = (sorting ?? "name asc").Trim().ToLowerInvariant();
		IOrderedQueryable<Tenant> ordered = order switch
		{
			"name" or "name asc" => query.OrderBy(x => x.Name),
			"name desc" => query.OrderByDescending(x => x.Name),
			"institutename" or "institutename asc" => query.OrderBy(x => EF.Property<string>(x, HostTenantConsts.InstituteNameProperty)),
			"institutename desc" => query.OrderByDescending(x => EF.Property<string>(x, HostTenantConsts.InstituteNameProperty)),
			"isactive" or "isactive asc" => query.OrderBy(x => EF.Property<bool>(x, HostTenantConsts.IsActiveProperty)),
			"isactive desc" => query.OrderByDescending(x => EF.Property<bool>(x, HostTenantConsts.IsActiveProperty)),
			_ => throw new BusinessException(HostTenantConsts.InvalidSorting)
		};
		return (count, await ordered.ThenBy(x => x.Name).ThenBy(x => x.Id).Skip(skip).Take(take).ToListAsync());
	}
}
