using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using ShikshaMitra.TenantSettings.Divisions;
using System;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.Configurations.Divisions;

public class EfCoreDivisionRepository(IDbContextProvider<ShikshaMitraDbContext> dbContextProvider)
	: EfCoreRepository<ShikshaMitraDbContext, Division, Guid>(dbContextProvider), IDivisionRepository
{
	public async Task<IQueryable<DivisionRoomBooking>> GetRoomBookingsAsync()
	{
		var tenantId = CurrentTenant.Id;
		return (await GetDbSetAsync())
			.Where(x => x.TenantId == tenantId && x.Standard.TenantId == tenantId && x.RoomId.HasValue)
			.Select(x => new DivisionRoomBooking
			{
				DivisionId = x.Id,
				DivisionName = x.Name,
				StandardId = x.StandardId,
				AcademicYearId = x.Standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId,
				RoomId = x.RoomId!.Value,
				ShiftId = x.Standard.ShiftId,
				ShiftName = x.Standard.Shift != null && x.Standard.Shift.TenantId == tenantId ? x.Standard.Shift.ShiftName : null,
				StartTime = x.Standard.Shift != null && x.Standard.Shift.TenantId == tenantId ? x.Standard.Shift.StartTime : null,
				EndTime = x.Standard.Shift != null && x.Standard.Shift.TenantId == tenantId ? x.Standard.Shift.EndTime : null,
			});
	}

	public async Task LockRoomBookingScheduleAsync()
	{
		var context = await GetDbContextAsync();
		if (!context.Database.IsNpgsql()) return;
		if (context.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
			throw new InvalidOperationException("Division room bookings require a Read Committed transaction.");

		// Timing edits can affect several rooms and years. Share the lock with assignment writes.
		var key = $"division-room-schedule:{CurrentTenant.Id}";
		await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))");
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
