using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Npgsql;

namespace ShikshaMitra.EntityFrameworkCore;

internal static class ProtectionRecovery
{
	public static async Task<T> ScalarAsync<T>(string connectionString, Func<NpgsqlCommand> create, object? value = null)
	{
		await using var connection = new NpgsqlConnection(connectionString);
		await connection.OpenAsync();
		await using var command = create();
		command.Connection = connection;
		if (value != null) command.Parameters.AddWithValue("value", value);
		return (T)(await command.ExecuteScalarAsync())!;
	}

	public static async Task RestoreIfRequestedAsync(NpgsqlConnectionStringBuilder source)
	{
		if (Environment.GetEnvironmentVariable("PROTECTION_RECOVERY_DRILL") != "1")
			return;

		if (source.Host != "127.0.0.1" ||
			source.Database is not ("student_protection_tests_drill" or "payroll_tests_drill" or "payroll_tests_statutory_drill"))
			throw new InvalidOperationException("Recovery requires an isolated loopback drill fixture.");

		var target = new NpgsqlConnectionStringBuilder(source.ConnectionString)
		{
			Database = source.Database + "_restore"
		};
		await using (var admin = new NpgsqlConnection(source.ConnectionString))
		{
			await admin.OpenAsync();
			await using var create = source.Database switch
			{
				"student_protection_tests_drill" => new NpgsqlCommand("CREATE DATABASE student_protection_tests_drill_restore TEMPLATE template0", admin),
				"payroll_tests_drill" => new NpgsqlCommand("CREATE DATABASE payroll_tests_drill_restore TEMPLATE template0", admin),
				"payroll_tests_statutory_drill" => new NpgsqlCommand("CREATE DATABASE payroll_tests_statutory_drill_restore TEMPLATE template0", admin),
				_ => throw new InvalidOperationException("Unknown fixture.")
			};
			await create.ExecuteNonQueryAsync();
		}

		var archive = Path.GetTempFileName();
		try
		{
			await RunAsync("pg_dump", source, "--format=custom", "--file", archive);
			await RunAsync("pg_restore", target, "--single-transaction", "--exit-on-error", archive);
			source.Database = target.Database;
		}
		finally
		{
			File.Delete(archive);
		}
	}

	private static async Task RunAsync(string tool, NpgsqlConnectionStringBuilder db, params string[] arguments)
	{
		var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true };
		start.Environment["PGPASSWORD"] = db.Password;
		start.Environment.Remove("PGHOSTADDR");
		start.Environment.Remove("PGSERVICE");
		foreach (var argument in new[] { "--no-password", "--host", "127.0.0.1", "--port",
			db.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--username", db.Username!,
			"--dbname", db.Database! })
			start.ArgumentList.Add(argument);
		foreach (var argument in arguments)
			start.ArgumentList.Add(argument);
		using var process = Process.Start(start) ?? throw new InvalidOperationException(tool);
		await process.WaitForExitAsync();
		if (process.ExitCode != 0)
			throw new InvalidOperationException($"{tool} failed with exit code {process.ExitCode}.");
	}
}
