using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Calendar.Holidays;

public interface IHolidayRepository : IRepository<Holiday, Guid>
{
    Task<List<Holiday>> GetByNameAsync(string name, bool includeDetails = false);

    Task<List<Holiday>> GetAllAsync(bool includeDetails = false);

    Task<List<Holiday>> GetByTypeAsync(Guid typeId, bool includeDetails = false);

    Task<List<Holiday>> GetByDateRangeAsync(DateOnly startDate, DateOnly endDate, bool includeDetails = false);

    Task<bool> ExistsByNameAsync(string name);
}
