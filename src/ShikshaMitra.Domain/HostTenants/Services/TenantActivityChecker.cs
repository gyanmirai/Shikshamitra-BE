using System;
using System.Threading.Tasks;
using Volo.Abp.Domain.Services;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HostTenants;

public class TenantActivityChecker(IHostTenantQueryRepository repository, ICurrentTenant currentTenant, IUnitOfWorkManager unitOfWorkManager) : DomainService
{
	public Task<bool> IsActiveAsync(Guid? tenantId) => tenantId is { } id
		? ReadHostAsync(() => repository.IsActiveAsync(id))
		: Task.FromResult(true);

	internal Task<TenantConfiguration?> FindConfigurationAsync(Guid id) =>
		ReadHostAsync(() => repository.FindConfigurationAsync(id));

	private async Task<T> ReadHostAsync<T>(Func<Task<T>> read)
	{
		// Tenant resolution runs before UseUnitOfWork. A fresh host read also avoids reusing
		// a tenant-bound context or a tracked status from an earlier check in the request.
		using (currentTenant.Change(null))
		using (var unit = unitOfWorkManager.Begin(requiresNew: true, isTransactional: false))
		{
			var result = await read();
			await unit.CompleteAsync();
			return result;
		}
	}
}
