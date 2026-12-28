using System;
using Npgsql;
using Volo.Abp.Data;

namespace ShikshaMitra.Settings;

internal static class DefaultDatabasePool
{
	// The page and its shared header can start six simultaneous reads after an idle period.
	// Retain connections already opened on demand without increasing the pool limit.
	private const int EntryConnections = 6;

	public static void Configure(AbpDbConnectionOptions options)
	{
		var connection = options.ConnectionStrings.Default;
		if (string.IsNullOrWhiteSpace(connection)) return;

		var settings = new NpgsqlConnectionStringBuilder(connection);
		if (!settings.Pooling || settings.MaxPoolSize <= 0 || string.IsNullOrWhiteSpace(settings.Host) ||
			settings.Host.Contains(',') || settings.ShouldSerialize("Minimum Pool Size")) return;

		settings.MinPoolSize = Math.Min(EntryConnections, settings.MaxPoolSize);
		options.ConnectionStrings.Default = settings.ConnectionString;
	}
}
