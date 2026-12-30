using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Fees.FeeCollection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

public class EfCoreDueFeeRepository(IDbContextProvider<ShikshaMitraDbContext> dbContextProvider)
	: EfCoreRepository<ShikshaMitraDbContext, DueFee, Guid>(dbContextProvider),
	  IDueFeeRepository
{
	public async Task<List<DueFee>> ReadSummaryScopeAsync(Guid academicYearId, Guid[] studentIds, Guid[] accountIds,
		CancellationToken cancellationToken = default)
	{
		var db = await GetDbContextAsync();
		return await (from due in db.Set<DueFee>()
			join head in db.FeeHeads on due.FeeHeadId equals head.Id
			where head.AcademicYearId == academicYearId &&
				(due.StudentId.HasValue && Enumerable.Contains(studentIds, due.StudentId.Value) ||
				 due.FinanceFeeAccountId.HasValue && Enumerable.Contains(accountIds, due.FinanceFeeAccountId.Value))
			select due).AsNoTracking().ToListAsync(cancellationToken);
	}

	public async Task<bool> ExistsForStudentAsync(Guid studentId, CancellationToken ct = default)
	{
		var dbSet = await GetDbSetAsync();
		return await dbSet.AnyAsync(x => x.StudentId == studentId, ct);
	}

	public async Task<bool> ExistsForStudentInPeriodAsync(
		Guid studentId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
	{
		var dbSet = await GetDbSetAsync();
		return await dbSet.AnyAsync(x => x.StudentId == studentId &&
			((x.CoverageStartDate.HasValue && x.CoverageEndDate.HasValue &&
				x.CoverageStartDate.Value <= periodEnd && x.CoverageEndDate.Value >= periodStart) ||
			 (!x.CoverageStartDate.HasValue && x.Year >= periodStart.Year && x.Year <= periodEnd.Year)), ct);
	}

	public async Task LockForReminderDeliveryAsync(Guid tenantId, Guid dueFeeId, CancellationToken ct = default)
	{
		var db = await GetDbContextAsync();
		await db.Database.ExecuteSqlInterpolatedAsync($"""
			SELECT 1 FROM "Finance_DueFees"
			WHERE "TenantId" = {tenantId} AND "Id" = {dueFeeId} AND NOT "IsDeleted"
			FOR SHARE
			""", ct);
	}
}
