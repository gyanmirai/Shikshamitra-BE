using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.EntityFrameworkCore.Security.UserScope;

public class EfCoreUserScopeHierarchyReadStore(
	IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: IUserScopeHierarchyReadStore, ITransientDependency, IUnitOfWorkEnabled
{
	// Use Enumerable.Contains explicitly to avoid span overloads in EF expression trees.
	public async Task<List<ScopeBoardRow>> GetBoardsAsync(Guid[] yearIds, CancellationToken cancellationToken)
	{
		var db = await contexts.GetDbContextAsync();
		return await db.Set<EducationBoard>().AsNoTracking()
			.Where(row => row.TenantId == tenant.Id && Enumerable.Contains(yearIds, row.AcademicYearId))
			.Select(row => new ScopeBoardRow(row.Id, row.AcademicYearId, row.Type))
			.ToListAsync(cancellationToken);
	}

	public async Task<List<ScopeMediumRow>> GetMediumsAsync(Guid[] boardIds, CancellationToken cancellationToken)
	{
		var db = await contexts.GetDbContextAsync();
		return await db.Set<EducationMedium>().AsNoTracking()
			.Where(row => row.TenantId == tenant.Id && Enumerable.Contains(boardIds, row.EducationBoardId))
			.Select(row => new ScopeMediumRow(row.Id, row.EducationBoardId, row.Name))
			.ToListAsync(cancellationToken);
	}

	public async Task<List<ScopeStageRow>> GetStagesAsync(Guid[] mediumIds, CancellationToken cancellationToken)
	{
		var db = await contexts.GetDbContextAsync();
		return await db.Set<EducationMediumStage>().AsNoTracking()
			.Where(row => row.TenantId == tenant.Id && Enumerable.Contains(mediumIds, row.EducationMediumId))
			.Select(row => new ScopeStageRow(row.Id, row.EducationMediumId, row.Name, row.SortOrder))
			.ToListAsync(cancellationToken);
	}

	public async Task<List<ScopeStandardRow>> GetStandardsAsync(Guid[] stageIds, CancellationToken cancellationToken)
	{
		var db = await contexts.GetDbContextAsync();
		return await db.Set<Standard>().AsNoTracking()
			.Where(row => row.TenantId == tenant.Id && Enumerable.Contains(stageIds, row.EducationMediumStageId))
			.Select(row => new ScopeStandardRow(row.Id, row.EducationMediumStageId, row.Name, row.SortOrder))
			.ToListAsync(cancellationToken);
	}

	public async Task<List<ScopeDivisionRow>> GetDivisionsAsync(Guid[] standardIds, CancellationToken cancellationToken)
	{
		var db = await contexts.GetDbContextAsync();
		return await db.Set<Division>().AsNoTracking()
			.Where(row => row.TenantId == tenant.Id && Enumerable.Contains(standardIds, row.StandardId))
			.Select(row => new ScopeDivisionRow(row.Id, row.StandardId, row.Name, row.RoomNumber, row.SortOrder))
			.ToListAsync(cancellationToken);
	}
}
