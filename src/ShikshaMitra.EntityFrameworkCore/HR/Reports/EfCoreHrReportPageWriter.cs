using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Reports;

public class EfCoreHrReportPageWriter(IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: IHrReportPageWriter, ITransientDependency
{
	public async Task WriteBatchAsync(IReadOnlyList<HrReportRunPage> pages)
	{
		if (tenant.Id == null || pages.Any(page => page.TenantId != tenant.Id))
			throw new InvalidOperationException("Report pages must belong to the current school.");

		// Flush into the capture transaction. Only release these pages, leaving the run tracked.
		var db = await contexts.GetDbContextAsync();
		await db.Set<HrReportRunPage>().AddRangeAsync(pages);
		await db.SaveChangesAsync();
		foreach (var page in pages) db.Entry(page).State = EntityState.Detached;
	}
}
