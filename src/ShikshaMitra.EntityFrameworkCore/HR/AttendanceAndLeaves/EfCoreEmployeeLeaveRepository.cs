using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class EfCoreEmployeeLeaveRepository(
	IDbContextProvider<ShikshaMitraDbContext> dbContextProvider, IDataFilter historyFilter)
	: EfCoreRepository<ShikshaMitraDbContext, EmployeeLeave, Guid>(dbContextProvider), IEmployeeLeaveRepository
{
	private static int _sqliteNextPublicId;

	public override async Task<EmployeeLeave> InsertAsync(
		EmployeeLeave entity,
		bool autoSave = false,
		CancellationToken cancellationToken = default)
	{
		await EnsureSqlitePublicIdAsync(entity, cancellationToken);
		return await base.InsertAsync(entity, autoSave, cancellationToken);
	}

	public async Task<EmployeeLeave?> FindWithoutDetailsAsync(Guid id, CancellationToken cancellationToken = default)
	{
		var dbSet = await GetDbSetAsync();
		return await dbSet
			.IgnoreAutoIncludes()
			.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
	}

	private async Task EnsureSqlitePublicIdAsync(EmployeeLeave entity, CancellationToken cancellationToken)
	{
		if (entity.PublicId > 0)
		{
			return;
		}

		var dbContext = await GetDbContextAsync();
		if (!string.Equals(
			    dbContext.Database.ProviderName,
			    "Microsoft.EntityFrameworkCore.Sqlite",
			    StringComparison.OrdinalIgnoreCase))
		{
			return;
		}

		var maxPublicId = await dbContext.Set<EmployeeLeave>()
			.Select(x => (int?)x.PublicId)
			.MaxAsync(cancellationToken) ?? 0;
		var nextPublicId = Math.Max(
			Interlocked.Increment(ref _sqliteNextPublicId),
			maxPublicId + 1);

		typeof(EmployeeLeave)
			.GetProperty(nameof(EmployeeLeave.PublicId))!
			.SetValue(entity, nextPublicId);
	}

	public async Task<bool> HasOverlappingLeaveAsync(
		Guid employeeId,
		DateTimeOffset startDate,
		DateTimeOffset endDate,
		Guid? excludeLeaveId = null)
	{
		var dbSet = await GetDbSetAsync();
		var query = dbSet.Where(x =>
			x.EmployeeId == employeeId &&
			!x.IsDeleted &&
			(x.Status == EmployeeLeaveStatusType.Pending ||
			 x.Status == EmployeeLeaveStatusType.Approved ||
			 x.Status == EmployeeLeaveStatusType.Reviewed));

		if (excludeLeaveId.HasValue)
		{
			query = query.Where(x => x.Id != excludeLeaveId.Value);
		}

		var candidateLeaves = await query.ToListAsync();
		return candidateLeaves.Any(x =>
			(x.StartDate <= startDate && x.EndDate >= startDate) ||
			(x.StartDate <= endDate && x.EndDate >= endDate) ||
			(x.StartDate >= startDate && x.EndDate <= endDate));
	}
}
