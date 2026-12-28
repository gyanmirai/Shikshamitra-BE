using System;
using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.TenantSettings.InitialSetup;

public interface IInitialSetupQuery
{
	Task<bool> IsCompletedAsync(Guid tenantId, CancellationToken cancellationToken);
	Task<bool> IsReadyAsync(Guid tenantId, Guid? yearId, Guid? divisionId, CancellationToken cancellationToken);
}
