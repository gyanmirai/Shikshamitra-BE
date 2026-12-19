using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Calendar.Holidays;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.HR.Calendar.Holidays;

public class EFCoreHolidayRepository : EfCoreRepository<ShikshaMitraDbContext, Holiday, Guid>, IHolidayRepository
{
    public EFCoreHolidayRepository(IDbContextProvider<ShikshaMitraDbContext> dbContextProvider)
        : base(dbContextProvider)
    {
    }

    public async Task<List<Holiday>> GetByNameAsync(string name, bool includeDetails = false)
    {
        var query = (await GetQueryableAsync())
            .Where(x => x.HolidayName.Contains(name));

        return await AsyncExecuter.ToListAsync(query);
    }

    public async Task<List<Holiday>> GetAllAsync(bool includeDetails = false)
    {
        return await AsyncExecuter.ToListAsync(await GetQueryableAsync());
    }

    public async Task<List<Holiday>> GetByTypeAsync(Guid typeId, bool includeDetails = false)
    {
        var query = (await GetQueryableAsync())
            .Where(x => x.HolidayTypeId == typeId);

        return await AsyncExecuter.ToListAsync(query);
    }

    public async Task<List<Holiday>> GetByDateRangeAsync(DateOnly startDate, DateOnly endDate, bool includeDetails = false)
    {
        var query = (await GetQueryableAsync())
            .Where(x => x.StartDate >= startDate && x.EndDate <= endDate);

        return await AsyncExecuter.ToListAsync(query);
    }

    public async Task<bool> ExistsByNameAsync(string name)
    {
        var query = (await GetQueryableAsync())
            .Where(x => x.HolidayName == name);

        return await AsyncExecuter.AnyAsync(query);
    }
}
