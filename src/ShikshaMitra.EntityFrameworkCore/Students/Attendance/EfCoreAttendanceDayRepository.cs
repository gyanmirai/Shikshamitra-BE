using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.Attendance;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.Students.Attendance;

public class EfCoreAttendanceDayRepository(IDbContextProvider<ShikshaMitraDbContext> dbContextProvider)
	: EfCoreRepository<ShikshaMitraDbContext, AttendanceDay, Guid>(dbContextProvider), IAttendanceDayRepository
{
	public async Task<AttendanceDay?> FindByDateAndDivisionAsync(
		Guid academicYearId,
		Guid standardId,
		Guid divisionId,
		DateTime date,
		bool includeEntries = false,
		CancellationToken cancellationToken = default)
	{
		var dbSet = await GetDbSetAsync();
		var query = dbSet.IgnoreAutoIncludes();

		if (includeEntries)
		{
			query = query.Include(ad => ad.Entries);
		}

		return await query
			.FirstOrDefaultAsync(ad =>
				ad.AcademicYearId == academicYearId &&
				ad.StandardId == standardId &&
				ad.DivisionId == divisionId &&
				ad.Date == date.Date,
				cancellationToken);
	}

	public async Task<AttendanceDay?> GetWithEntriesAsync(
		Guid id,
		CancellationToken cancellationToken = default)
	{
		var dbSet = await GetDbSetAsync();

		return await dbSet
			.IgnoreAutoIncludes()
			.Include(ad => ad.Entries)
			.FirstOrDefaultAsync(ad => ad.Id == id, cancellationToken);
	}

	public async Task<List<AttendanceDay>> ListWithEntriesAsync(Guid academicYearId, Guid[] divisionIds, DateTime date, Guid[] studentIds)
	{
		return await (await GetDbSetAsync()).AsNoTracking().IgnoreAutoIncludes()
			.Include(day => day.Entries.Where(entry => Enumerable.Contains(studentIds, entry.StudentId)))
			.Where(day => day.TenantId == CurrentTenant.Id && day.AcademicYearId == academicYearId && day.Date == date.Date &&
				Enumerable.Contains(divisionIds, day.DivisionId)).ToListAsync(GetCancellationToken());
	}
}
