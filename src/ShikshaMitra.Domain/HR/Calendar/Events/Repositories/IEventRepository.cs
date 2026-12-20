using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Calendar.Events;

public interface IEventRepository : IRepository<Event, Guid>
{
    Task<List<Event>> GetAllAsync(bool includeDetails = false);

    Task<List<Event>> GetByTypeAsync(Guid eventTypeId, bool includeDetails = false);

    Task<List<Event>> GetByDateRangeAsync(DateTimeOffset fromDate, DateTimeOffset toDate, bool includeDetails = false);

    Task<bool> ExistsByTitleAsync(string title);
}
