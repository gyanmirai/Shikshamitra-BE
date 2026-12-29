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

	internal static async Task PrepareAsync(ShikshaMitraDbContext db, bool pending, bool evidencePending, bool maintenanceConfirmed)
	{
		db.HrStatutoryProtectionMaintenanceConfirmed = maintenanceConfirmed;
		if (!pending && !evidencePending) return;
		var connection = (NpgsqlConnection)db.Database.GetDbConnection();
		var opened = connection.State != ConnectionState.Open;
		if (opened) await connection.OpenAsync();
		try
		{
			if ((!pending || !await HasPopulatedStorageAsync(connection, null, CancellationToken.None)) &&
				(!evidencePending || !await HasEvidenceAsync(connection, null, CancellationToken.None))) return;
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
		if (eventData.CommandSource != CommandSource.Migrations) return result;
		var evidence = command.CommandText.Contains(EvidenceMarker, StringComparison.Ordinal);
		if (!evidence && !command.CommandText.Contains(ConversionMarker, StringComparison.Ordinal)) return result;
		if (command.Connection is not NpgsqlConnection connection || command.Transaction is not NpgsqlTransaction transaction ||
			eventData.Context is not ShikshaMitraDbContext db)
			throw new InvalidOperationException("HR statutory storage conversion requires the PostgreSQL migration transaction.");
		if (evidence)
		{
			await ConvertEvidenceAsync(connection, transaction, db, cancellationToken);
			return result;
		}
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
}
