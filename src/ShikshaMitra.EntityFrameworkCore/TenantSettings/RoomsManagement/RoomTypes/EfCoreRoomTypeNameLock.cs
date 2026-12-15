using System;
using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;

public class EfCoreRoomTypeNameLock(IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: IRoomTypeNameLock, ITransientDependency
{
	public async Task AcquireAsync()
	{
		var db = await contexts.GetDbContextAsync();
		if (!db.Database.IsNpgsql()) return;
		if (db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
			throw new InvalidOperationException("Room type name changes require a Read Committed transaction.");

		var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"room-type-name:{tenant.Id:N}"));
		var key = BinaryPrimitives.ReadInt64BigEndian(digest);
		await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})");
	}
}
