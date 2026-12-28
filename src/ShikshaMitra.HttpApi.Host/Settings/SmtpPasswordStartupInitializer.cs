using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Volo.Abp.Emailing;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.SettingManagement;
using Volo.Abp.SettingManagement.EntityFrameworkCore;
using Volo.Abp.Settings;
using Volo.Abp.Uow;

namespace ShikshaMitra.Settings;

internal static class SmtpPasswordStartupInitializer
{
	private static readonly long LockKey = BinaryPrimitives.ReadInt64BigEndian(
		SHA256.HashData(Encoding.UTF8.GetBytes("ShikshaMitra.Settings/GlobalSmtpPassword")));

	public static async Task ConfigureAsync(IServiceProvider services)
	{
		var password = services.GetRequiredService<IConfiguration>()["Settings:SmtpPassword"];
		if (string.IsNullOrEmpty(password)) return;

		await using var scope = services.CreateAsyncScope();
		var scopedServices = scope.ServiceProvider;
		var settingManager = scopedServices.GetService<SettingManager>();
		if (settingManager is null) return;

		using var unit = scopedServices.GetRequiredService<IUnitOfWorkManager>()
			.Begin(requiresNew: true, isTransactional: true);
		var database = await scopedServices.GetRequiredService<IDbContextProvider<ISettingManagementDbContext>>()
			.GetDbContextAsync();
		if (database.Database.IsNpgsql())
		{
			if (database.Database.CurrentTransaction is null)
				throw new InvalidOperationException("SMTP password initialization requires a PostgreSQL transaction.");
			await database.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({LockKey})");
		}

		await ReconcileIdenticalDuplicatesAsync(database);
		await settingManager.SetGlobalAsync(EmailSettingNames.Smtp.Password, password);
		await unit.CompleteAsync();
	}

	private static async Task ReconcileIdenticalDuplicatesAsync(ISettingManagementDbContext database)
	{
		var matches = await database.Settings.Where(setting => setting.Name == EmailSettingNames.Smtp.Password &&
			setting.ProviderName == GlobalSettingValueProvider.ProviderName && setting.ProviderKey == null)
			.OrderBy(setting => setting.Id).ToListAsync();
		if (matches.Count < 2) return;
		if (matches.Any(setting => !string.Equals(setting.Value, matches[0].Value, StringComparison.Ordinal)))
			throw new InvalidOperationException("Conflicting global SMTP password settings require operator review.");

		database.Settings.RemoveRange(matches.Skip(1));
		await database.SaveChangesAsync();
	}
}
