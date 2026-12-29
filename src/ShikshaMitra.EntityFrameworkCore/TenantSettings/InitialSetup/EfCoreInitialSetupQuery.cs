using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.TenantSettings.InitialSetup;

public sealed class EfCoreInitialSetupQuery(IDbContextProvider<EmployeeDirectoryDbContext> directory,
	IDbContextProvider<ShikshaMitraDbContext> setup) : IInitialSetupQuery, ITransientDependency
{
	public async Task<bool> IsCompletedAsync(Guid tenantId, CancellationToken cancellationToken)
	{
		var db = await directory.GetDbContextAsync();
		var progress = db.Set<InstituteSetupProgress>().Where(x => x.TenantId == tenantId);
		// Keep the indexed, common path free of the six-table fallback's query planning cost.
		var completed = await progress.Select(x => (bool?)x.CompletedAt.HasValue).SingleOrDefaultAsync(cancellationToken);
		if (completed.HasValue) return completed.Value;

		var legacy = db.Set<InstituteSetupExtraProperties>().Where(x => x.TenantId == tenantId);
		var divisions = ReadyDivisions(db, tenantId, null, null);

		// Recheck in the same statement as the fallback so a concurrently saved workflow still wins.
		return await progress.DefaultIfEmpty()
			.Select(saved => saved != null ? saved.CompletedAt.HasValue :
				legacy.Any() ? legacy.Any(x => x.State == InstituteSetupState.SetupCompleted) : divisions.Any())
			.SingleAsync(cancellationToken);
	}

	public async Task<bool> IsReadyAsync(Guid tenantId, Guid? yearId, Guid? divisionId, CancellationToken cancellationToken)
	{
		// Setup edits must check the selected structure in the original write context.
		var db = await setup.GetDbContextAsync();
		return await ReadyDivisions(db, tenantId, yearId, divisionId).AnyAsync(cancellationToken);
	}

	private static IQueryable<Guid> ReadyDivisions(DbContext db, Guid tenantId, Guid? yearId, Guid? divisionId) =>
		from division in db.Set<Division>()
		join standard in db.Set<Standard>() on division.StandardId equals standard.Id
		join stage in db.Set<EducationMediumStage>() on standard.EducationMediumStageId equals stage.Id
		join medium in db.Set<EducationMedium>() on stage.EducationMediumId equals medium.Id
		join board in db.Set<EducationBoard>() on medium.EducationBoardId equals board.Id
		join year in db.Set<AcademicYear>() on board.AcademicYearId equals year.Id
		where division.TenantId == tenantId && standard.TenantId == tenantId && stage.TenantId == tenantId &&
			medium.TenantId == tenantId && board.TenantId == tenantId && year.TenantId == tenantId &&
			(!divisionId.HasValue || division.Id == divisionId) && division.Strength > 0 &&
			(!yearId.HasValue || board.AcademicYearId == yearId) && year.EndDate > year.StartDate
		select division.Id;
}
