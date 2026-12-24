using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
namespace ShikshaMitra.EntityFrameworkCore.HR.WorkShifts;
public class EmployeeShiftWriteFence(IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant) : IEmployeeShiftWriteFence, ITransientDependency
{
	public Task LockAsync(Guid employeeId) => LockManyAsync([employeeId]);

	public async Task LockManyAsync(IReadOnlyCollection<Guid> employeeIds)
	{
		if (employeeIds.Count == 0) return;
		var db = await contexts.GetDbContextAsync();
		if (!db.Database.IsNpgsql()) return;
		var ids = employeeIds.ToArray();
		// Every writer takes the same school fence first, then employee rows in UUID order.
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			SELECT 1 FROM "AppEmployees"
			WHERE "TenantId" = {tenant.Id} AND "Id" = ANY({ids})
			ORDER BY "Id" FOR UPDATE
			""");
	}
}
