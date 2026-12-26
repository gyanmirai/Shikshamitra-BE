using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using NpgsqlTypes;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.Security.Encryption;

namespace ShikshaMitra.Students;

/// <summary>Converts existing student identifiers and saved form evidence inside the schema migration transaction.</summary>
internal sealed class StudentProtectionStorageMigration : DbCommandInterceptor
{
	internal const string MigrationId = "20261224180000_ProtectStudentSensitiveData";
	internal const string MaintenanceSetting = "ShikshaMitra:Deployment:StudentProtectionMaintenanceConfirmed";
	private const string Marker = "-- ShikshaMitra Student protection migration checkpoint";
	internal const string ConversionCommand = Marker + """

		DO $student$
		BEGIN
			IF current_setting('shikshamitra.student_protection_verified', true) IS DISTINCT FROM 'true' THEN
				RAISE EXCEPTION 'Student sensitive storage requires the verified application migration.';
			END IF;
		END $student$;
		""";
	internal static readonly StudentProtectionStorageMigration Instance = new();

	// These fixed identifiers are schema-owned, never supplied by an HTTP request.
	private sealed record Field(string Column, string Purpose, bool Json = false);
	private sealed record Store(string Table, Field[] Fields);
	private static readonly Store[] Stores =
	[
		new("StudentFamilyDetails", [
			new("FatherDetails_AadharNo", "Family.Father.Aadhaar"),
			new("MotherDetails_AadharNo", "Family.Mother.Aadhaar"),
			new("GuardianDetails_AadharNo", "Family.Guardian.Aadhaar")]),
		new("AppStudentAdditionalDetails", [new("AdharNo", "Additional.Aadhaar"), new("PanNo", "Additional.PAN")]),
		new("StudentBankDetails", [new("AccountNo", "Bank.AccountNo")]),
		new("AppAdmissionApplicants", [new("ExtraProperties", "Admission.Applicant.Extras")]),
		new("AppAdmissionFormFieldValues", [new("ValueJson", "Admission.Value")]),
		new("AppAdmissionFormSubmissions", [new("SnapshotJson", "Admission.Submission")]),
		new("AppAdmissionFormChangeHistories", [new("ChangedFieldsJson", "Admission.Change")]),
		new("AppAdmissionParentRegistrations", [new("ProposedValuesJson", "Admission.ParentProposal")]),
		new("AppStudentRecordChanges", [new("BeforeJson", "Records.Change.BeforeJson", true), new("PayloadJson", "Records.Change.PayloadJson", true)]),
		new("AppStudentRecordCustomProfiles", [new("ValuesJson", "Records.CustomValues")])
	];

	internal static async Task PrepareAsync(ShikshaMitraDbContext db, bool pending, bool confirmed, IStringEncryptionService legacyEncryption)
	{
		db.StudentProtectionMaintenanceConfirmed = confirmed;
		db.LegacyStudentEncryption = legacyEncryption;
		if (!pending) return;
		var connection = (NpgsqlConnection)db.Database.GetDbConnection();
		var opened = connection.State != ConnectionState.Open;
		if (opened) await connection.OpenAsync();
		try
		{
			if (await HasPopulatedStorageAsync(connection, null, CancellationToken.None))
			{
				EnsureMaintenance(confirmed);
				_ = StudentFieldProtection.Current;
			}
		}
		finally { if (opened) await connection.CloseAsync(); }
	}

	public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
		CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
	{
		if (eventData.CommandSource != CommandSource.Migrations || !command.CommandText.Contains(Marker, StringComparison.Ordinal))
			return result;
		if (command.Connection is not NpgsqlConnection connection || command.Transaction is not NpgsqlTransaction transaction ||
			eventData.Context is not ShikshaMitraDbContext db)
			throw new InvalidOperationException("Student protection requires the PostgreSQL migration transaction.");
		if (await HasPopulatedStorageAsync(connection, transaction, cancellationToken))
		{
			EnsureMaintenance(db.StudentProtectionMaintenanceConfirmed);
			_ = StudentFieldProtection.Current;
			foreach (var store in Stores)
				await ConvertStoreAsync(connection, transaction, store, cancellationToken);
			await ConvertAadhaarAsync(connection, transaction, db.LegacyStudentEncryption
				?? throw new InvalidOperationException("Legacy Aadhaar encryption service is required."), cancellationToken);
		}
		await RedactHistoricalAuditAsync(connection, transaction, cancellationToken);
		await using var verified = new NpgsqlCommand("SELECT set_config('shikshamitra.student_protection_verified', 'true', true)", connection, transaction);
		await verified.ExecuteScalarAsync(cancellationToken);
		return result;
	}

	private static void EnsureMaintenance(bool confirmed)
	{
		if (!confirmed)
			throw new InvalidOperationException("Populated student storage requires a coordinated backup, maintenance deployment and configured protection keys. " +
				$"Confirm {MaintenanceSetting} for the dedicated migrator invocation.");
	}

	private static async Task<bool> HasPopulatedStorageAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken)
	{
		foreach (var table in Stores.Select(store => store.Table).Append("AppStudentIdentityCompliances"))
		{
			await using var exists = new NpgsqlCommand("SELECT to_regclass(@table) IS NOT NULL", connection, transaction);
			exists.Parameters.AddWithValue("table", $"\"{table}\"");
			if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken))!) continue;
			await using var populated = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM \"{table}\")", connection, transaction);
			if ((bool)(await populated.ExecuteScalarAsync(cancellationToken))!) return true;
		}
		return false;
	}

	private static async Task ConvertStoreAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Store store, CancellationToken cancellationToken)
	{
		var columns = string.Join(", ", store.Fields.Select(field => $"\"{field.Column}\"::text"));
		var select = $"SELECT \"Id\", \"TenantId\", {columns} FROM \"{store.Table}\" WHERE @after IS NULL OR \"Id\" > @after ORDER BY \"Id\" LIMIT 100";
		var assignments = string.Join(", ", store.Fields.Select((field, i) => $"\"{field.Column}\" = @v{i}" + (field.Json ? "::jsonb" : "")));
		var update = $"UPDATE \"{store.Table}\" SET {assignments} WHERE \"Id\" = @id";
		await ConvertBatchesAsync(connection, transaction, select, store.Fields.Length, async row =>
		{
			await using var cmd = new NpgsqlCommand(update, connection, transaction);
			cmd.Parameters.AddWithValue("id", row.Id);
			for (var i = 0; i < store.Fields.Length; i++)
			{
				var value = row.Values[i];
				var field = store.Fields[i];
				var protectedValue = value == null ? null : ProtectVerified(row.Tenant, field.Purpose, value);
				if (protectedValue != null && field.Json) protectedValue = JsonSerializer.Serialize(protectedValue);
				cmd.Parameters.Add($"v{i}", NpgsqlDbType.Text).Value = (object?)protectedValue ?? DBNull.Value;
			}
			await UpdateOneAsync(cmd, cancellationToken);
		}, cancellationToken);
	}

	private static async Task ConvertAadhaarAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
		IStringEncryptionService legacyEncryption, CancellationToken cancellationToken)
	{
		const string select = """
			SELECT "Id", "TenantId", "AadhaarEncrypted", "AadhaarHash" FROM "AppStudentIdentityCompliances"
			WHERE @after IS NULL OR "Id" > @after ORDER BY "Id" LIMIT 100
			""";
		const string update = """
			UPDATE "AppStudentIdentityCompliances" SET "AadhaarEncrypted"=@encrypted, "AadhaarHash"=@fingerprint WHERE "Id"=@id
			""";
		await ConvertBatchesAsync(connection, transaction, select, 2, async row =>
		{
			if (row.Values[0] == null)
			{
				if (row.Values[1] != null) throw new InvalidOperationException("A legacy Aadhaar lookup has no recoverable encrypted value.");
				return;
			}
			string? clear;
			try { clear = legacyEncryption.Decrypt(row.Values[0]); }
			catch (Exception) { throw new InvalidOperationException("Legacy Aadhaar conversion failed. Verify the original encryption configuration."); }
			if (clear == null || clear.Length != 12 || clear.Any(character => !char.IsDigit(character)))
				throw new InvalidOperationException("Legacy Aadhaar conversion requires a valid recoverable identifier.");
			await using var cmd = new NpgsqlCommand(update, connection, transaction);
			cmd.Parameters.AddWithValue("id", row.Id);
			cmd.Parameters.AddWithValue("encrypted", ProtectVerified(row.Tenant, "Identity.Aadhaar", clear));
			cmd.Parameters.AddWithValue("fingerprint", StudentFieldProtection.Current.Lookup(row.Tenant, "Aadhaar", clear));
			await UpdateOneAsync(cmd, cancellationToken);
		}, cancellationToken);
	}

	private static string ProtectVerified(Guid? tenant, string field, string clear)
	{
		var encrypted = StudentFieldProtection.ProtectText(tenant, field, clear);
		if (!string.Equals(StudentFieldProtection.ReadText(tenant, field, encrypted), clear, StringComparison.Ordinal))
			throw new InvalidOperationException("Student protection conversion verification failed.");
		return encrypted;
	}

	private sealed record Row(Guid Id, Guid? Tenant, string?[] Values);

	private static async Task ConvertBatchesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string select,
		int columnCount, Func<Row, Task> convert, CancellationToken cancellationToken)
	{
		Guid? after = null;
		while (true)
		{
			var rows = new List<Row>();
			await using (var cmd = new NpgsqlCommand(select, connection, transaction))
			{
				cmd.Parameters.Add("after", NpgsqlDbType.Uuid).Value = (object?)after ?? DBNull.Value;
				await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
				while (await reader.ReadAsync(cancellationToken))
				{
					var values = new string?[columnCount];
					for (var i = 0; i < values.Length; i++) values[i] = reader.IsDBNull(i + 2) ? null : reader.GetString(i + 2);
					rows.Add(new(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), values));
				}
			}
			if (rows.Count == 0) return;
			foreach (var row in rows) await convert(row);
			after = rows[^1].Id;
		}
	}

	private static async Task UpdateOneAsync(NpgsqlCommand command, CancellationToken cancellationToken)
	{
		if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
			throw new InvalidOperationException("Student protection conversion did not update exactly one row.");
	}

	private static async Task RedactHistoricalAuditAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
	{
		const string sql = """
			UPDATE "AbpAuditLogActions" SET "Parameters" = '{}'
			WHERE "ServiceName" LIKE 'ShikshaMitra.Students.%' OR "ServiceName" LIKE 'ShikshaMitra.Controllers.Student%' OR "ServiceName" LIKE 'ShikshaMitra.HttpApi.Controllers.Student%';
			UPDATE "AbpEntityPropertyChanges" p SET "OriginalValue" = NULL, "NewValue" = NULL
			FROM "AbpEntityChanges" e WHERE p."EntityChangeId" = e."Id"
				AND e."EntityTypeFullName" LIKE 'ShikshaMitra.Students.%'
				AND p."PropertyName" ~* '(aadhaar|aadhar|adhar|panNo|accountNo|hash|payloadJson|beforeJson|snapshotJson|valueJson|changedFieldsJson|proposedValuesJson|valuesJson|extraProperties)';
			""";
		await using var cmd = new NpgsqlCommand(sql, connection, transaction);
		await cmd.ExecuteNonQueryAsync(cancellationToken);
	}
}
