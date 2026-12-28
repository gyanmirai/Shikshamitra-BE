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

internal sealed class HrStatutoryProtectionStorageMigration : DbCommandInterceptor
{
	internal const string MigrationId = "20261228231328_ProtectHrStatutoryIdentifiers";
	internal const string MaintenanceSetting = "ShikshaMitra:Deployment:HrStatutoryProtectionMaintenanceConfirmed";
	private const string ConversionMarker = "-- ShikshaMitra HR statutory identifier protection migration checkpoint";
	internal const string ConversionCommand = ConversionMarker + """

		DO $hr_statutory$
		BEGIN
			IF (EXISTS (SELECT 1 FROM "AppEmployeePayrollDetails" WHERE "EpfNumber" IS NOT NULL OR "UanNumber" IS NOT NULL)
				OR EXISTS (SELECT 1 FROM "HR_EmployeeStatutoryProfileVersions"
					WHERE "PfNumber" IS NOT NULL OR "UanNumber" IS NOT NULL OR "EsicInsuranceNumber" IS NOT NULL))
				AND current_setting('shikshamitra.hr_statutory_protection_verified', true) IS DISTINCT FROM 'true' THEN
				RAISE EXCEPTION 'Populated HR statutory storage requires the verified coordinated application conversion.';
			END IF;
		END $hr_statutory$;
		""";
	internal static readonly HrStatutoryProtectionStorageMigration Instance = new();

	internal static async Task PrepareAsync(ShikshaMitraDbContext db, bool pending, bool maintenanceConfirmed)
	{
		db.HrStatutoryProtectionMaintenanceConfirmed = maintenanceConfirmed;
		if (!pending) return;
		var connection = (NpgsqlConnection)db.Database.GetDbConnection();
		var opened = connection.State != ConnectionState.Open;
		if (opened) await connection.OpenAsync();
		try
		{
			if (!await HasPopulatedStorageAsync(connection, null, CancellationToken.None)) return;
			EnsureMaintenanceConfirmed(maintenanceConfirmed);
			_ = EmployeeFieldProtection.Current;
		}
		finally
		{
			if (opened) await connection.CloseAsync();
		}
	}

	public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
		CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
	{
		if (eventData.CommandSource != CommandSource.Migrations ||
			!command.CommandText.Contains(ConversionMarker, StringComparison.Ordinal)) return result;
		if (command.Connection is not NpgsqlConnection connection || command.Transaction is not NpgsqlTransaction transaction ||
			eventData.Context is not ShikshaMitraDbContext db)
			throw new InvalidOperationException("HR statutory storage conversion requires the PostgreSQL migration transaction.");
		if (!await HasPopulatedStorageAsync(connection, transaction, cancellationToken)) return result;
		EnsureMaintenanceConfirmed(db.HrStatutoryProtectionMaintenanceConfirmed);
		var protection = EmployeeFieldProtection.Current;
		await ConvertPayrollDetailsAsync(connection, transaction, protection, cancellationToken);
		await ConvertStatutoryVersionsAsync(connection, transaction, protection, cancellationToken);
		await using var verified = new NpgsqlCommand("SELECT set_config('shikshamitra.hr_statutory_protection_verified', 'true', true)", connection, transaction);
		await verified.ExecuteScalarAsync(cancellationToken);
		return result;
	}

	private static async Task ConvertPayrollDetailsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
		EmployeeFieldProtection protection, CancellationToken cancellationToken)
	{
		const string countSql = """SELECT count(*) FROM "AppEmployeePayrollDetails" WHERE "EpfNumber" IS NOT NULL OR "UanNumber" IS NOT NULL""";
		const string select = """
			SELECT p."Id", e."TenantId", p."EpfNumber", p."UanNumber"
			FROM "AppEmployeePayrollDetails" p JOIN "AppEmployees" e ON e."Id" = p."EmployeeId"
			WHERE (p."EpfNumber" IS NOT NULL OR p."UanNumber" IS NOT NULL) AND (@after IS NULL OR p."Id" > @after)
			ORDER BY p."Id" LIMIT @take
			""";
		const string update = """UPDATE "AppEmployeePayrollDetails" SET "EpfNumber" = @epf, "UanNumber" = @uan WHERE "Id" = @id""";
		await ConvertBatchesAsync(connection, transaction, countSql, select, 100,
			reader => (Id: reader.GetGuid(0), Tenant: Tenant(reader, 1), Epf: Text(reader, 2), Uan: Text(reader, 3)),
			row => row.Id, async row =>
			{
				await using var command = new NpgsqlCommand(update, connection, transaction);
				command.Parameters.AddWithValue("id", row.Id);
				AddText(command, "epf", ProtectText(protection, row.Tenant, "Payroll.EpfNumber", row.Epf));
				AddText(command, "uan", ProtectText(protection, row.Tenant, "Payroll.UanNumber", row.Uan));
				await UpdateOneAsync(command, cancellationToken);
			}, cancellationToken);
	}

	private static async Task ConvertStatutoryVersionsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
		EmployeeFieldProtection protection, CancellationToken cancellationToken)
	{
		const string countSql = """SELECT count(*) FROM "HR_EmployeeStatutoryProfileVersions" WHERE "PfNumber" IS NOT NULL OR "UanNumber" IS NOT NULL OR "EsicInsuranceNumber" IS NOT NULL""";
		const string select = """
			SELECT "Id", "TenantId", "PfNumber", "UanNumber", "EsicInsuranceNumber"
			FROM "HR_EmployeeStatutoryProfileVersions"
			WHERE ("PfNumber" IS NOT NULL OR "UanNumber" IS NOT NULL OR "EsicInsuranceNumber" IS NOT NULL) AND (@after IS NULL OR "Id" > @after)
			ORDER BY "Id" LIMIT @take
			""";
		const string update = """UPDATE "HR_EmployeeStatutoryProfileVersions" SET "PfNumber" = @pf, "UanNumber" = @uan, "EsicInsuranceNumber" = @esic WHERE "Id" = @id""";
		await ConvertBatchesAsync(connection, transaction, countSql, select, 100,
			reader => (Id: reader.GetGuid(0), Tenant: Tenant(reader, 1), Pf: Text(reader, 2), Uan: Text(reader, 3), Esic: Text(reader, 4)),
			row => row.Id, async row =>
			{
				await using var command = new NpgsqlCommand(update, connection, transaction);
				command.Parameters.AddWithValue("id", row.Id);
				AddText(command, "pf", ProtectText(protection, row.Tenant, "Statutory.PfNumber", row.Pf));
				AddText(command, "uan", ProtectText(protection, row.Tenant, "Statutory.UanNumber", row.Uan));
				AddText(command, "esic", ProtectText(protection, row.Tenant, "Statutory.EsicInsuranceNumber", row.Esic));
				await UpdateOneAsync(command, cancellationToken);
			}, cancellationToken);
	}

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
