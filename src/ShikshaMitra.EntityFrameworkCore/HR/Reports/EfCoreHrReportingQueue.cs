using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Reports;

public class EfCoreHrReportingQueue(IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant, IClock clock)
	: IHrReportingQueue, ITransientDependency
{
	private const int Slots = 2;
	private const int WaitingPerSchool = 4;
	private const int Admission = 0x48524144;
	private const int Fleet = 0x4852464C;
	private const int School = 0x48525343;

	public async Task<bool> HasCapacityAsync(Guid? tenantId)
	{
		if (tenantId != tenant.Id) throw new InvalidOperationException("Report submission requires the current school.");
		var db = await contexts.GetDbContextAsync();
		if (!db.Database.IsNpgsql()) return true;
		// The request transaction also publishes the run and its ABP notification.
		await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({Admission}, {tenantId.GetHashCode()})");
		DateTimeOffset now = clock.Now;
		var waiting = await db.HrReportRuns.Where(x => x.TenantId == tenantId && x.ExpiresAt > now &&
				(x.Status == "Queued" || x.ExcelStatus == "Queued" || x.PdfStatus == "Queued"))
			.Select(x => (x.Status == "Queued" ? 1 : 0) + (x.ExcelStatus == "Queued" ? 1 : 0) + (x.PdfStatus == "Queued" ? 1 : 0))
			.Take(WaitingPerSchool).ToListAsync();
		return waiting.Sum() < WaitingPerSchool;
	}

	public async Task<bool> TryDispatchAsync(Func<HrReportingWork, Task> execute)
	{
		if (tenant.Id.HasValue) throw new InvalidOperationException("Only the host may dispatch report work.");
		var db = await contexts.GetDbContextAsync();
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
					// A competing worker may have completed this head between selection and lock acquisition.
					// Keep our notification in that case so the next queued run still gets a turn.
					var pending = await db.HrReportRuns.IgnoreQueryFilters().AnyAsync(x => !x.IsDeleted &&
						x.Id == work.RunId && x.TenantId == work.TenantId && x.AttemptId == work.AttemptId &&
						(work.Format == null ? x.Status == "Queued" :
							work.Format == "excel" ? x.ExcelStatus == "Queued" : x.PdfStatus == "Queued"));
					if (!pending) return false;
					await execute(work);
				}
				finally { await UnlockAsync(School, key); }
				return true;
			}
			return heads.Count == 0;
		}
	}
}
