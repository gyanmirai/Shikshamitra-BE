using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using NpgsqlTypes;
using ShikshaMitra.Students;

namespace ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;

internal sealed class AdmissionApplicantContactLookupMigration : DbCommandInterceptor
{
	internal static readonly AdmissionApplicantContactLookupMigration Instance = new();
	private const string Marker = "-- Admission applicant contact lookup backfill";
	internal const string Checkpoint = Marker + """

		DO $lookup$
		BEGIN
			IF current_setting('shikshamitra.admission_contact_lookup_verified', true) IS DISTINCT FROM 'true' THEN
				RAISE EXCEPTION 'Admission contact index requires the application migrator with student protection keys.';
			END IF;
		END $lookup$;
		""";

	public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
		=> NonQueryExecutingAsync(command, eventData, result).AsTask().GetAwaiter().GetResult();

	public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
		InterceptionResult<int> result, CancellationToken cancellationToken = default)
	{
		if (eventData.CommandSource != CommandSource.Migrations || !command.CommandText.Contains(Marker, StringComparison.Ordinal)) return result;
		if (command.Connection is not NpgsqlConnection connection || command.Transaction is not NpgsqlTransaction transaction)
			throw new InvalidOperationException("Admission contact lookup backfill requires the PostgreSQL migration transaction.");
		Guid? after = null;
		while (true)
		{
			var batch = new List<(Guid Id, Guid? TenantId, string EncryptedExtras)>();
			await using (var select = new NpgsqlCommand("""
				SELECT "Id", "TenantId", "ExtraProperties" FROM "AppAdmissionApplicants"
				WHERE (@after IS NULL OR "Id" > @after) AND "ParentContactLookupKeys" IS NULL
				ORDER BY "Id" LIMIT 200
				""", connection, transaction))
			{
				select.Parameters.Add("after", NpgsqlDbType.Uuid).Value = (object?)after ?? DBNull.Value;
				await using var reader = await select.ExecuteReaderAsync(cancellationToken);
				while (await reader.ReadAsync(cancellationToken))
					batch.Add((reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetString(2)));
			}
			foreach (var row in batch)
			{
				using var extras = JsonDocument.Parse(StudentFieldProtection.ReadText(row.TenantId, "Admission.Applicant.Extras", row.EncryptedExtras));
				var keys = AdmissionApplicantContactLookup.FromProperties(row.TenantId, name => extras.RootElement.TryGetProperty(name, out var value)
					&& value.ValueKind != JsonValueKind.Null ? value.ToString() : null);
				await using var update = new NpgsqlCommand("UPDATE \"AppAdmissionApplicants\" SET \"ParentContactLookupKeys\" = @keys WHERE \"Id\" = @id", connection, transaction);
				update.Parameters.AddWithValue("keys", NpgsqlDbType.Array | NpgsqlDbType.Text, keys);
				update.Parameters.AddWithValue("id", row.Id);
				await update.ExecuteNonQueryAsync(cancellationToken);
			}
			if (batch.Count < 200) break;
			after = batch[^1].Id;
		}
		await using var verified = new NpgsqlCommand("SELECT set_config('shikshamitra.admission_contact_lookup_verified', 'true', true)", connection, transaction);
		await verified.ExecuteScalarAsync(cancellationToken);
		return result;
	}
}
