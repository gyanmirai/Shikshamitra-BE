using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;

public sealed class AttendanceMailClaimStore(
	ICurrentTenant tenant, IDbContextProvider<ShikshaMitraDbContext> contexts)
	: IAttendanceMailClaimStore, ITransientDependency
{
	public async Task<List<NotificationInfo>> LockNextAsync(DateTime cutoff, int limit, CancellationToken cancellationToken)
	{
		if (tenant.Id is not Guid school) throw new InvalidOperationException("A school is required for attendance email.");
		var db = await contexts.GetDbContextAsync();
		if (!db.Database.IsNpgsql())
			return await db.NotificationInfos.Where(x => x.TenantId == school && x.DueAt <= cutoff)
				.OrderBy(x => x.DueAt).ThenBy(x => x.Id).Take(limit).ToListAsync(cancellationToken);

		// Keep the row locked through eligibility checks and claim commit only. SMTP runs separately.
		if (db.Database.CurrentTransaction == null)
			throw new InvalidOperationException("Attendance mail claims require a transaction.");
		return await db.NotificationInfos.FromSqlInterpolated($"""
			SELECT * FROM "AppNotificationInfos"
			WHERE "TenantId" = {school} AND "DueAt" <= {cutoff}
			ORDER BY "DueAt", "Id" LIMIT {limit} FOR UPDATE SKIP LOCKED
			""").OrderBy(x => x.DueAt).ThenBy(x => x.Id).ToListAsync(cancellationToken);
	}
}
