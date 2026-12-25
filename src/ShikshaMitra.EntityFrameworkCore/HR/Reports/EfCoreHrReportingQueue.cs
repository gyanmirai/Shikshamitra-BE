using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;
using Volo.Abp.Data;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Reports;

public class EfCoreHrReportingQueue(IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant, IClock clock,
	IConnectionStringResolver connections)
	: IHrReportingQueue, ITransientDependency
{
	private const int Slots = 2;
	private const int WaitingPerSchool = 4;
	private const int Admission = 0x48524144;
	private const int Fleet = 0x4852464C;
	private const int School = 0x48525343;

	public async Task ListenAsync(Action wake, CancellationToken token)
	{
		if (tenant.Id.HasValue) throw new InvalidOperationException("Only the host may listen for reports.");
		var connection = await connections.ResolveAsync(ConnectionStrings.DefaultConnectionStringName);
		var settings = new NpgsqlConnectionStringBuilder(connection) { Pooling = false, Multiplexing = false };
		await using var listener = new NpgsqlConnection(settings.ConnectionString);
		await listener.OpenAsync(token);
		await using var listen = new NpgsqlCommand("LISTEN hr_report_ready", listener);
		await listen.ExecuteNonQueryAsync(token);
		// Subscribe before scanning. A restart, missed notification or lost slot cannot strand queued jobs.
		wake();
		while (!token.IsCancellationRequested)
		{
			await listener.WaitAsync(TimeSpan.FromSeconds(30), token);
			wake();
		}
	}

	public async Task<bool> TryAdmitAsync(Guid? tenantId)
	{
		if (tenantId != tenant.Id) throw new InvalidOperationException("Report submission requires the current school.");
		var db = await contexts.GetDbContextAsync();
		if (!db.Database.IsNpgsql()) return true;
		// The same transaction persists the run and emits a payload-free wake-up on commit.
		await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({Admission}, {tenantId.GetHashCode()})");
		DateTimeOffset now = clock.Now;
		var waiting = await db.HrReportRuns.Where(x => x.TenantId == tenantId && x.ExpiresAt > now &&
				(x.Status == "Queued" || x.ExcelStatus == "Queued" || x.PdfStatus == "Queued"))
			.Select(x => (x.Status == "Queued" ? 1 : 0) + (x.ExcelStatus == "Queued" ? 1 : 0) + (x.PdfStatus == "Queued" ? 1 : 0))
			.Take(WaitingPerSchool).ToListAsync();
		if (waiting.Sum() >= WaitingPerSchool) return false;
		await db.Database.ExecuteSqlRawAsync("NOTIFY hr_report_ready");
		return true;
	}

	public async Task<bool> TryDispatchAsync(Func<HrReportingWork, Task> execute)
	{
		if (tenant.Id.HasValue) throw new InvalidOperationException("Only the host may dispatch report work.");
		var db = await contexts.GetDbContextAsync();
		if (!db.Database.IsNpgsql()) return false;
		// Hold session locks on this connection only. Job transactions use their own scopes.
		// A disconnect releases both locks. Hash collisions only serialize unrelated schools.
		await db.Database.OpenConnectionAsync();
		try
		{
			for (var slot = 0; slot < Slots; slot++)
			{
				if (!await TryLockAsync(Fleet, slot)) continue;
				try { return await DispatchAsync(); }
				finally { await UnlockAsync(Fleet, slot); }
			}
			return false;
		}
		finally { await db.Database.CloseConnectionAsync(); }

		Task<bool> TryLockAsync(int group, int key) =>
			db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({group}, {key}) AS \"Value\"").SingleAsync();

		Task UnlockAsync(int group, int key) =>
			db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock({group}, {key})");

		async Task<bool> DispatchAsync()
		{
			// Cross-school selection is restricted to routing metadata. Only one other slot can be busy.
			// A recent completion moves a school behind schools that have waited longer.
			var heads = await db.Database.SqlQueryRaw<HrReportingWork>("""
				WITH candidates AS (
					SELECT DISTINCT ON ("TenantId") "Id", "TenantId", "AttemptId", "DataSource", "Status",
						"ExcelStatus", COALESCE("LastModificationTime", "CreationTime") AS queued
					FROM "HR_ReportRuns"
					WHERE NOT "IsDeleted" AND "ExpiresAt" > now() AND ("Status" = 'Queued'
						OR ("Status" = 'Completed' AND ("ExcelStatus" = 'Queued' OR "PdfStatus" = 'Queued')))
					ORDER BY "TenantId", queued, "Id"
				), history AS (
					SELECT "TenantId", MAX("LastModificationTime") AS served FROM "HR_ReportRuns"
					WHERE NOT "IsDeleted" AND "Status" IN ('Completed','Failed','Running') AND "ExpiresAt" > now()
						AND "ExcelStatus" <> 'Queued' AND "PdfStatus" <> 'Queued'
					GROUP BY "TenantId"
				)
				SELECT c."Id" AS "RunId", c."TenantId", c."AttemptId", c."DataSource" LIKE 'table:%' AS "IsTable",
					CASE WHEN c."Status" = 'Queued' THEN NULL WHEN c."ExcelStatus" = 'Queued' THEN 'excel' ELSE 'pdf' END AS "Format"
				FROM candidates c
				LEFT JOIN history ON history."TenantId" IS NOT DISTINCT FROM c."TenantId"
				ORDER BY history.served NULLS FIRST, c.queued, c."Id"
				""").Take(Slots).ToListAsync();
			foreach (var work in heads)
			{
				var key = work.TenantId.GetHashCode();
				if (!await TryLockAsync(School, key)) continue;
				try
				{
					// A competing worker can complete a head between selection and lock acquisition.
					var pending = await db.HrReportRuns.IgnoreQueryFilters().AnyAsync(x => !x.IsDeleted &&
						x.Id == work.RunId && x.TenantId == work.TenantId && x.AttemptId == work.AttemptId &&
						(work.Format == null ? x.Status == "Queued" :
							work.Format == "excel" ? x.ExcelStatus == "Queued" : x.PdfStatus == "Queued"));
					if (!pending) continue;
					await execute(work);
				}
				finally { await UnlockAsync(School, key); }
				return true;
			}
			return false;
		}
	}
}
