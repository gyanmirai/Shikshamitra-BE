using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Employees;

internal sealed partial class HrProtectionStorageMigration : DbCommandInterceptor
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
}
