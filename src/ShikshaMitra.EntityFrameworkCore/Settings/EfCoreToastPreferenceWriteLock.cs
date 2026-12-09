using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.SettingManagement.EntityFrameworkCore;

namespace ShikshaMitra.Settings;

public class EfCoreToastPreferenceWriteLock(IDbContextProvider<ISettingManagementDbContext> contexts)
	: IToastPreferenceWriteLock, ITransientDependency
{
	public async Task AcquireAsync(Guid userId)
	{
		var db = await contexts.GetDbContextAsync();
		if (!db.Database.IsNpgsql()) return;
		if (db.Database.CurrentTransaction is null)
			throw new InvalidOperationException("Toast preference updates require a transaction.");

		var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"toast-preferences/{userId:N}"));
		var key = BinaryPrimitives.ReadInt64BigEndian(hash);
		await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})");
	}
}
