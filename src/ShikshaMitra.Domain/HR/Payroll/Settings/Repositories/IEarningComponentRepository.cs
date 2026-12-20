using System;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.Settings;

public interface IEarningComponentRepository : IRepository<EarningComponent, Guid>
{
	Task<bool> IsNameExistsAsync(string name, Guid? excludeId = null);

	Task<EarningComponent?> FindByNameAsync(string name);

	Task<IAsyncDisposable> AcquireDependencyGraphMutationLockAsync(
		Guid? tenantId,
		CancellationToken cancellationToken = default);
}
