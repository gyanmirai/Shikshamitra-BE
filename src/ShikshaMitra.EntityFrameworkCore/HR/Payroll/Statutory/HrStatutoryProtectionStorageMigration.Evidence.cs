using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Employees;

internal sealed partial class HrStatutoryProtectionStorageMigration
{
	internal const string EvidenceMigrationId = "20261229071028_ProtectHrPayrollEvidence";
	private const string EvidenceMarker = "-- ShikshaMitra HR payroll evidence conversion checkpoint";

	// Fixed, migration-specific schema. Do not derive the historical columns from the current EF model.
	private static readonly (string Table, string Purpose, string[] Fields)[] Evidence =
	[
		("AppEmployeeStatutoryEnrollments", "Enrollment", ["InsuranceNumber"]),
		("HR_PayrollRunItems", "Run", ["EmployeeStateInsuranceNumber", "StatutoryApplicationJson"]),
		("HR_SalarySlips", "Slip", ["EmployeeStateInsuranceNumber", "StatutoryApplicationJson"]),
		("HR_PayrollPreviewEmployees", "Preview", ["ItemJson"]),
		("HR_PayslipCorrections", "Correction", ["OriginalSnapshotJson", "CandidateJson"]),
		("HR_ReportRuns", "Report", ["ResultJson"]),
		("HR_ReportRunPages", "Report", ["RowsJson"])
	];

	private static string HasValues(string[] fields) =>
		string.Join(" OR ", fields.Select(name => $"\"{name}\" IS NOT NULL"));

	internal static string EvidenceCommand => EvidenceMarker + "\n" + $"""
		DO $hr_evidence$
		BEGIN
			IF ({string.Join(" OR ", Evidence.Select(x => $"EXISTS (SELECT 1 FROM \"{x.Table}\" WHERE {HasValues(x.Fields)})"))})
				AND current_setting('shikshamitra.hr_evidence_verified', true) IS DISTINCT FROM 'true' THEN
				RAISE EXCEPTION 'Populated payroll evidence requires coordinated application conversion.';
			END IF;
		END $hr_evidence$;
		""";

	private static async Task<bool> HasEvidenceAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken token)
	{
		foreach (var (table, _, fields) in Evidence)
		{
			// Earlier baselines can omit a table or individual columns. Only populated values need conversion.
			await using var exists = new NpgsqlCommand("""
				SELECT ARRAY(SELECT attname::text FROM pg_attribute
					WHERE attrelid = to_regclass(@table) AND attname::text = ANY(@fields) AND NOT attisdropped)
				""", connection, transaction);
			exists.Parameters.AddWithValue("table", $"\"{table}\"");
			exists.Parameters.AddWithValue("fields", fields);
			var available = (string[])(await exists.ExecuteScalarAsync(token))!;
			if (available.Length == 0) continue;
			var filter = $" WHERE {HasValues(available)}";
			await using var query = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM \"{table}\"{filter})", connection, transaction);
			if ((bool)(await query.ExecuteScalarAsync(token))!) return true;
		}
		return false;
	}

	private static async Task ConvertEvidenceAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
		ShikshaMitraDbContext db, CancellationToken token)
	{
		if (!await HasEvidenceAsync(connection, transaction, token)) return;
		EnsureMaintenanceConfirmed(db.HrStatutoryProtectionMaintenanceConfirmed);
		var protection = EmployeeFieldProtection.Current;
		foreach (var (table, purpose, fields) in Evidence)
		{
			var source = $"\"{table}\" WHERE ({HasValues(fields)})";
			var columns = string.Join(", ", fields.Select(name => $"\"{name}\""));
			var set = string.Join(", ", fields.Select((name, i) => $"\"{name}\" = @p{i}"));
			var select = $"SELECT \"Id\", \"TenantId\", {columns} FROM {source} AND (@after IS NULL OR \"Id\" > @after) ORDER BY \"Id\" LIMIT @take";
			await ConvertBatchesAsync(connection, transaction, $"SELECT count(*) FROM {source}", select, 20,
				reader => (Id: reader.GetGuid(0), Tenant: Tenant(reader, 1), Values: fields.Select((_, i) => Text(reader, i + 2)).ToArray()),
				row => row.Id, async row =>
				{
					await using var update = new NpgsqlCommand($"UPDATE \"{table}\" SET {set} WHERE \"Id\" = @id", connection, transaction);
					update.Parameters.AddWithValue("id", row.Id);
					for (var i = 0; i < fields.Length; i++)
						AddText(update, $"p{i}", ProtectText(protection, row.Tenant, $"{purpose}.{fields[i]}", row.Values[i]));
					await UpdateOneAsync(update, token);
				}, token);
		}
		await using var verified = new NpgsqlCommand("SELECT set_config('shikshamitra.hr_evidence_verified', 'true', true)", connection, transaction);
		await verified.ExecuteScalarAsync(token);
	}
}
