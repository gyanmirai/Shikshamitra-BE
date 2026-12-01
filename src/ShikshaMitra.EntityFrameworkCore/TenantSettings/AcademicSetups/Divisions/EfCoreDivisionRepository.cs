using Microsoft.EntityFrameworkCore;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.Configurations.Divisions;

public class EfCoreDivisionRepository(IDbContextProvider<ShikshaMitraDbContext> dbContextProvider)
	: EfCoreRepository<ShikshaMitraDbContext, Division, Guid>(dbContextProvider), IDivisionRepository
{
	public async Task<IQueryable<Guid>> GetAssignedRoomIdsAsync(Guid standardId, Guid? excludedDivisionId = null)
	{
		var context = await GetDbContextAsync();
		var tenantId = CurrentTenant.Id;
		var years = context.Set<Standard>().Where(x => x.Id == standardId && x.TenantId == tenantId)
			.Select(x => x.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId);
		return (await GetDbSetAsync())
			.Where(x => x.TenantId == tenantId && x.RoomId.HasValue
				&& (x.StandardId != standardId || x.Id != excludedDivisionId)
				&& years.Contains(x.Standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId))
			.Select(x => x.RoomId!.Value);
	}

	public async Task LockRoomForAssignmentAsync(Guid roomId)
	{
		var context = await GetDbContextAsync();
		if (!context.Database.IsNpgsql()) return;
		if (context.Database.CurrentTransaction == null)
			throw new InvalidOperationException("Division room assignments require a transactional unit of work.");

		// Keep the room locked through commit so a second assignment sees the first one.
		await context.Database.ExecuteSqlInterpolatedAsync($"""
			SELECT 1 FROM "academic_Rooms"
			WHERE "Id" = {roomId} AND "TenantId" IS NOT DISTINCT FROM {CurrentTenant.Id}
			FOR UPDATE
			""");
	}

	public async Task<Division?> FindByNameAndStandardIdAsync(string name, Guid standardId, Guid? excludedId = null)
	{
		DbSet<Division> dbSet = await GetDbSetAsync();
		var normalizedName = name.Trim().ToLower();
		return await dbSet.FirstOrDefaultAsync(division =>
			division.Id != excludedId && division.StandardId == standardId &&
			division.Name.Trim().ToLower() == normalizedName
		);
	}
}
