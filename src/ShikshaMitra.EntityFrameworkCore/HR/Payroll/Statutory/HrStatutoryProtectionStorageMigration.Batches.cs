using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using NpgsqlTypes;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Employees;

internal sealed partial class HrStatutoryProtectionStorageMigration : DbCommandInterceptor
{
	private static async Task ConvertBatchesAsync<T>(NpgsqlConnection connection, NpgsqlTransaction transaction,
		string countSql, string selectSql, int batchSize, Func<NpgsqlDataReader, T> read, Func<T, Guid> id,
		Func<T, Task> convert, CancellationToken cancellationToken)
	{
		await using var count = new NpgsqlCommand(countSql, connection, transaction);
		var expected = (long)(await count.ExecuteScalarAsync(cancellationToken))!;
		Guid? after = null;
		long converted = 0;
		while (true)
		{
			var rows = new List<T>(batchSize);
			await using (var select = new NpgsqlCommand(selectSql, connection, transaction))
			{
				select.Parameters.Add("after", NpgsqlDbType.Uuid).Value = (object?)after ?? DBNull.Value;
				select.Parameters.AddWithValue("take", batchSize);
				await using var reader = await select.ExecuteReaderAsync(cancellationToken);
				while (await reader.ReadAsync(cancellationToken)) rows.Add(read(reader));
			}
			if (rows.Count == 0) break;
			foreach (var row in rows) { await convert(row); converted++; }
			after = id(rows[^1]);
		}
		if (converted != expected || (long)(await count.ExecuteScalarAsync(cancellationToken))! != expected)
			throw new InvalidOperationException("HR statutory storage conversion row verification failed.");
	}

	private static async Task UpdateOneAsync(NpgsqlCommand command, CancellationToken cancellationToken)
	{
		if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
			throw new InvalidOperationException("HR statutory storage conversion did not update exactly one record.");
	}

	private static void EnsureMaintenanceConfirmed(bool confirmed)
	{
		if (!confirmed)
			throw new InvalidOperationException("Populated HR statutory storage requires a coordinated maintenance deployment. " +
				"Verify the database backup, stop all old API and worker instances, configure the approved HR protection keys, " +
				$"and confirm {MaintenanceSetting} for the dedicated migrator invocation.");
	}

	private static async Task<bool> HasPopulatedStorageAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken)
	{
		foreach (var (table, whereClause) in new[]
		{
			("AppEmployeePayrollDetails", "\"EpfNumber\" IS NOT NULL OR \"UanNumber\" IS NOT NULL"),
			("HR_EmployeeStatutoryProfileVersions", "\"PfNumber\" IS NOT NULL OR \"UanNumber\" IS NOT NULL OR \"EsicInsuranceNumber\" IS NOT NULL")
		})
		{
			await using var exists = new NpgsqlCommand("SELECT to_regclass(@table) IS NOT NULL", connection, transaction);
			exists.Parameters.AddWithValue("table", $"\"{table}\"");
			if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken))!) continue;
			await using var populated = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM \"{table}\" WHERE {whereClause})", connection, transaction);
			if ((bool)(await populated.ExecuteScalarAsync(cancellationToken))!) return true;
		}
		return false;
	}

	private static Guid? Tenant(NpgsqlDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetGuid(index);
	private static string? Text(NpgsqlDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
	private static void AddText(NpgsqlCommand command, string name, string? value) =>
		command.Parameters.Add(name, NpgsqlDbType.Text).Value = (object?)value ?? DBNull.Value;

	private static string? ProtectText(EmployeeFieldProtection protection, Guid? tenant, string field, string? clear)
	{
		if (clear is null) return null;
		var bytes = Encoding.UTF8.GetBytes(clear);
		try
		{
			var encrypted = protection.Encrypt(tenant, field, bytes);
			var verified = protection.Decrypt(tenant, field, encrypted);
			try
			{
				if (!CryptographicOperations.FixedTimeEquals(bytes, verified))
					throw new InvalidOperationException("HR statutory storage conversion round-trip verification failed.");
				return Convert.ToBase64String(encrypted);
			}
			finally { CryptographicOperations.ZeroMemory(verified); }
		}
		finally { CryptographicOperations.ZeroMemory(bytes); }
	}
}
