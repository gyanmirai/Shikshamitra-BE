using System;
using System.Data.Common;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra.EntityFrameworkCore.HostTenants;

public class EfCoreHostTenantHrAvailabilityStore(
	IDbContextProvider<ShikshaMitraDbContext> provider,
	IConnectionStringResolver connectionStrings,
	ICurrentTenant currentTenant) : IHostTenantHrAvailabilityStore, ITransientDependency
{
	public async Task EnsureSharedDatabaseAsync()
	{
		var db = await provider.GetDbContextAsync();
		if (db.Database.GetDbConnection() is not NpgsqlConnection schoolConnection)
			return;

		string hostConnectionString;
		using (currentTenant.Change(null))
			hostConnectionString = await connectionStrings.ResolveAsync(ConnectionStrings.DefaultConnectionStringName);

		var host = new NpgsqlConnectionStringBuilder(hostConnectionString);
		var school = new NpgsqlConnectionStringBuilder(schoolConnection.ConnectionString);
		if (host.Host != school.Host || host.Port != school.Port ||
			(host.Database ?? host.Username) != (school.Database ?? school.Username))
			throw new BusinessException(HRErrorCodes.AttendanceAvailabilityUnavailable);
	}

	public async Task<Tenant?> FindAsync(Guid schoolId, bool forUpdate = false)
	{
		try
		{
			var db = await provider.GetDbContextAsync();
			var tenants = forUpdate ? db.Tenants.AsTracking() : db.Tenants.AsNoTracking();
			// One school and one collection. Read its status and routes from the same statement snapshot.
			return await tenants.Include(tenant => tenant.ConnectionStrings).AsSingleQuery()
				.SingleOrDefaultAsync(tenant => tenant.Id == schoolId);
		}
		catch (DbException error)
		{
			throw new BusinessException(HRErrorCodes.AttendanceAvailabilityUnavailable, innerException: error);
		}
	}

	public async Task AddChangeAsync(TenantHrAvailabilityChange change)
	{
		var db = await provider.GetDbContextAsync();
		await db.Set<TenantHrAvailabilityChange>().AddAsync(change);
	}
}
