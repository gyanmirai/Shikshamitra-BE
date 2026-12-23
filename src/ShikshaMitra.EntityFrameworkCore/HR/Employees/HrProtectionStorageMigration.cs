using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Employees;

internal sealed class HrProtectionStorageMigration : DbCommandInterceptor
{
	internal const string MigrationId = "20261223080725_ProtectEmployeeDataAndScopePayrollMonths";
	internal const string MaintenanceSetting = "ShikshaMitra:Deployment:HrProtectionMaintenanceConfirmed";
	private const string ConversionMarker = "-- ShikshaMitra HR protection migration checkpoint";
	internal const string ConversionCommand = ConversionMarker + """

		DO $hr$
		BEGIN
			IF (EXISTS (SELECT 1 FROM "AppEmployees") OR EXISTS (SELECT 1 FROM "AppEmployeePayrollDetails")
				OR EXISTS (SELECT 1 FROM "HR_PayslipDocuments"))
				AND current_setting('shikshamitra.hr_protection_verified', true) IS DISTINCT FROM 'true' THEN
				RAISE EXCEPTION 'Populated HR storage requires the verified coordinated application conversion.';
			END IF;
			IF EXISTS (SELECT 1 FROM "AppEmployees" WHERE "PanLookup" IS NULL OR "AdharLookup" IS NULL) THEN
				RAISE EXCEPTION 'Employee identifier conversion is incomplete.';
			END IF;
		END $hr$;
		""";
	internal static readonly HrProtectionStorageMigration Instance = new();

	internal static async Task PrepareAsync(ShikshaMitraDbContext db, bool pending, bool maintenanceConfirmed)
	{
		db.HrProtectionMaintenanceConfirmed = maintenanceConfirmed;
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
			throw new InvalidOperationException("HR storage conversion requires the PostgreSQL migration transaction.");
		if (!await HasPopulatedStorageAsync(connection, transaction, cancellationToken)) return result;
		EnsureMaintenanceConfirmed(db.HrProtectionMaintenanceConfirmed);
		var protection = EmployeeFieldProtection.Current;
		await ConvertEmployeesAsync(connection, transaction, protection, cancellationToken);
		await ConvertPayrollDetailsAsync(connection, transaction, protection, cancellationToken);
		await ConvertDocumentsAsync(connection, transaction, protection, cancellationToken);
		await using var verified = new NpgsqlCommand("SELECT set_config('shikshamitra.hr_protection_verified', 'true', true)", connection, transaction);
		await verified.ExecuteScalarAsync(cancellationToken);
		return result;
	}

	private static void EnsureMaintenanceConfirmed(bool confirmed)
	{
		if (!confirmed)
			throw new InvalidOperationException("Populated HR storage requires a coordinated maintenance deployment. " +
				"Verify the database backup, stop all old API and worker instances, configure the approved HR protection keys, " +
				$"and confirm {MaintenanceSetting} for the dedicated migrator invocation.");
	}

	private static async Task<bool> HasPopulatedStorageAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken)
	{
		foreach (var table in new[] { "AppEmployees", "AppEmployeePayrollDetails", "HR_PayslipDocuments" })
		{
			await using var exists = new NpgsqlCommand("SELECT to_regclass(@table) IS NOT NULL", connection, transaction);
			exists.Parameters.AddWithValue("table", $"\"{table}\"");
			if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken))!) continue;
			await using var populated = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM \"{table}\")", connection, transaction);
			if ((bool)(await populated.ExecuteScalarAsync(cancellationToken))!) return true;
		}
		return false;
	}

	private static async Task ConvertEmployeesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
		EmployeeFieldProtection protection, CancellationToken cancellationToken)
	{
		const string select = """
			SELECT "Id", "TenantId", "PanNo", "AdharNo", "BankDetails_BankName", "BankDetails_BranchName",
				"BankDetails_AccountHolderName", "BankDetails_AccountNumber", "BankDetails_IfscCode"
			FROM "AppEmployees" WHERE @after IS NULL OR "Id" > @after ORDER BY "Id" LIMIT @take
			""";
		const string update = """
			UPDATE "AppEmployees" SET "PanNo" = @pan, "AdharNo" = @aadhaar, "PanLookup" = @panLookup,
				"AdharLookup" = @aadhaarLookup, "BankDetails_BankName" = @bank, "BankDetails_BranchName" = @branch,
				"BankDetails_AccountHolderName" = @holder, "BankDetails_AccountNumber" = @account,
				"BankDetails_IfscCode" = @ifsc WHERE "Id" = @id
			""";
		await ConvertBatchesAsync(connection, transaction, "SELECT count(*) FROM \"AppEmployees\"", select, 100,
			reader => new EmployeeRow(reader.GetGuid(0), Tenant(reader, 1), reader.GetString(2), reader.GetString(3), ReadBank(reader, 4)),
			row => row.Id, async row =>
			{
				await using var command = new NpgsqlCommand(update, connection, transaction);
				command.Parameters.AddWithValue("id", row.Id);
				AddText(command, "pan", ProtectText(protection, row.Tenant, "Employee.PanNo", row.Pan));
				AddText(command, "aadhaar", ProtectText(protection, row.Tenant, "Employee.AdharNo", row.Aadhaar));
				AddText(command, "panLookup", EmployeeFieldProtection.PanLookup(row.Tenant, row.Pan));
				AddText(command, "aadhaarLookup", EmployeeFieldProtection.AdharLookup(row.Tenant, row.Aadhaar));
				AddBank(command, protection, row.Tenant, "Employee", row.Bank);
				await UpdateOneAsync(command, cancellationToken);
			}, cancellationToken);
	}

	private static async Task ConvertPayrollDetailsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
		EmployeeFieldProtection protection, CancellationToken cancellationToken)
	{
		const string select = """
			SELECT p."Id", e."TenantId", p."BankName", p."BranchName", p."AccountHolderName", p."AccountNumber", p."IfscCode"
			FROM "AppEmployeePayrollDetails" p JOIN "AppEmployees" e ON e."Id" = p."EmployeeId"
			WHERE @after IS NULL OR p."Id" > @after ORDER BY p."Id" LIMIT @take
			""";
		const string update = """
			UPDATE "AppEmployeePayrollDetails" SET "BankName" = @bank, "BranchName" = @branch,
				"AccountHolderName" = @holder, "AccountNumber" = @account, "IfscCode" = @ifsc WHERE "Id" = @id
			""";
		await ConvertBatchesAsync(connection, transaction, "SELECT count(*) FROM \"AppEmployeePayrollDetails\"", select, 100,
			reader => new PayrollRow(reader.GetGuid(0), Tenant(reader, 1), ReadBank(reader, 2)), row => row.Id, async row =>
			{
				await using var command = new NpgsqlCommand(update, connection, transaction);
				command.Parameters.AddWithValue("id", row.Id);
				AddBank(command, protection, row.Tenant, "Payroll", row.Bank);
				await UpdateOneAsync(command, cancellationToken);
			}, cancellationToken);
	}

	private static async Task ConvertDocumentsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
		EmployeeFieldProtection protection, CancellationToken cancellationToken)
	{
		const string select = """
			SELECT "Id", "TenantId", "FactsJson", "Pdf", "Sha256" FROM "HR_PayslipDocuments"
			WHERE @after IS NULL OR "Id" > @after ORDER BY "Id" LIMIT @take
			""";
		const string update = "UPDATE \"HR_PayslipDocuments\" SET \"FactsJson\" = @facts, \"Pdf\" = @pdf WHERE \"Id\" = @id";
		await ConvertBatchesAsync(connection, transaction, "SELECT count(*) FROM \"HR_PayslipDocuments\"", select, 8,
			reader => new DocumentRow(reader.GetGuid(0), Tenant(reader, 1), reader.GetString(2), reader.GetFieldValue<byte[]>(3), reader.GetString(4)),
			row => row.Id, async row =>
			{
				try
				{
					if (!string.Equals(Convert.ToHexString(SHA256.HashData(row.Pdf)), row.Sha256, StringComparison.OrdinalIgnoreCase))
						throw new InvalidOperationException("An issued payslip artifact failed its existing checksum verification.");
					await using var command = new NpgsqlCommand(update, connection, transaction);
					command.Parameters.AddWithValue("id", row.Id);
					AddText(command, "facts", ProtectText(protection, row.Tenant, "Payslip.Facts", row.Facts));
					command.Parameters.Add("pdf", NpgsqlDbType.Bytea).Value = ProtectBytes(protection, row.Tenant, "Payslip.Pdf", row.Pdf);
					await UpdateOneAsync(command, cancellationToken);
				}
				finally { CryptographicOperations.ZeroMemory(row.Pdf); }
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
			throw new InvalidOperationException("HR storage conversion row verification failed.");
	}

	private static async Task UpdateOneAsync(NpgsqlCommand command, CancellationToken cancellationToken)
	{
		if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
			throw new InvalidOperationException("HR storage conversion did not update exactly one record.");
	}

	private static Guid? Tenant(NpgsqlDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetGuid(index);
	private static string? Text(NpgsqlDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
	private static BankFields ReadBank(NpgsqlDataReader reader, int start) => new(Text(reader, start), Text(reader, start + 1),
		Text(reader, start + 2), Text(reader, start + 3), Text(reader, start + 4));

	private static void AddText(NpgsqlCommand command, string name, string? value) =>
		command.Parameters.Add(name, NpgsqlDbType.Text).Value = (object?)value ?? DBNull.Value;

	private static void AddBank(NpgsqlCommand command, EmployeeFieldProtection protection, Guid? tenant, string scope, BankFields bank)
	{
		AddText(command, "bank", ProtectText(protection, tenant, scope + ".BankName", bank.Bank));
		AddText(command, "branch", ProtectText(protection, tenant, scope + ".BranchName", bank.Branch));
		AddText(command, "holder", ProtectText(protection, tenant, scope + ".AccountHolderName", bank.Holder));
		AddText(command, "account", ProtectText(protection, tenant, scope + ".AccountNumber", bank.Account));
		AddText(command, "ifsc", ProtectText(protection, tenant, scope + ".IfscCode", bank.Ifsc));
	}

	private static string? ProtectText(EmployeeFieldProtection protection, Guid? tenant, string field, string? clear)
	{
		if (clear is null) return null;
		var bytes = Encoding.UTF8.GetBytes(clear);
		try { return Convert.ToBase64String(ProtectBytes(protection, tenant, field, bytes)); }
		finally { CryptographicOperations.ZeroMemory(bytes); }
	}

	private static byte[] ProtectBytes(EmployeeFieldProtection protection, Guid? tenant, string field, byte[] clear)
	{
		var encrypted = protection.Encrypt(tenant, field, clear);
		var verified = protection.Decrypt(tenant, field, encrypted);
		try
		{
			if (!CryptographicOperations.FixedTimeEquals(clear, verified))
				throw new InvalidOperationException("HR storage conversion round-trip verification failed.");
			return encrypted;
		}
		finally { CryptographicOperations.ZeroMemory(verified); }
	}

	private sealed record BankFields(string? Bank, string? Branch, string? Holder, string? Account, string? Ifsc);
	private sealed record EmployeeRow(Guid Id, Guid? Tenant, string Pan, string Aadhaar, BankFields Bank);
	private sealed record PayrollRow(Guid Id, Guid? Tenant, BankFields Bank);
	private sealed record DocumentRow(Guid Id, Guid? Tenant, string Facts, byte[] Pdf, string Sha256);
}
