using System;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.Settings;

public interface IDeductionComponentRepository : IRepository<DeductionComponent, Guid>
{
	Task<bool> IsNameExistsAsync(string name, Guid? excludeId = null);

	Task<DeductionComponent?> FindByNameAsync(string name);
}
