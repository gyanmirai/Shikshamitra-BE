using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Calendar.EventTypes;

public interface IEventTypeRepository : IRepository<EventType, Guid>
{
    Task<List<EventType>> GetByNameAsync(string name, bool includeDetails = false);

    Task<List<EventType>> GetAllAsync(bool includeDetails = false);

    Task<bool> ExistsByNameAsync(string name);
}
