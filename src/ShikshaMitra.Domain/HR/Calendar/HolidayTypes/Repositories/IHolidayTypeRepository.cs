using System;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Calendar.HolidayTypes;

public interface IHolidayTypeRepository : IRepository<HolidayType, Guid>
{
    Task<HolidayType?> GetByNameAsync(string name);

    Task<bool> ExistsByNameAsync(string name);
}
