using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public sealed class EfCoreTransportSettingsDependencyLock(
	IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: ITransportSettingsDependencyLock, ITransientDependency
{
	public Task AcquireAsync() => AcquireAsync(null);

	public Task AcquireAttendanceAsync(Guid tripId) => AcquireAsync(tripId);

	private async Task AcquireAsync(Guid? tripId)
	{
		var db = await contexts.GetDbContextAsync();
		if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
			return;
		if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction == null)
			throw new InvalidOperationException("Transport settings dependency changes require a database transaction.");

		var key = $"TransportSettings:{tenant.Id:D}";
		if (tripId.HasValue)
		{
			// Crew changes take the exclusive settings lock. Different trips can record attendance concurrently.
			await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({key}, 0))");
			var tripKey = $"TransportAttendance:{tenant.Id:D}:{tripId:D}";
			await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({tripKey}, 0))");
			return;
		}
		await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))");
	}
}
