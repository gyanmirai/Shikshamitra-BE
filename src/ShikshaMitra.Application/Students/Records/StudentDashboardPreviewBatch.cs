using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Records;

public sealed class StudentDashboardPreviewBatch(
	ICurrentTenant currentTenant,
	IUnitOfWorkManager units,
	ILogger<StudentDashboardPreviewBatch> logger) : ITransientDependency
{
	public async Task<(int Completed, int Failed)> RunAsync(
		IEnumerable<Guid> tenantIds, Func<Task> refresh, CancellationToken cancellationToken)
	{
		var completed = 0;
		var failed = 0;
		foreach (var tenantId in tenantIds)
		{
			cancellationToken.ThrowIfCancellationRequested();
			try
			{
				using (currentTenant.Change(tenantId))
				using (var unit = units.Begin(requiresNew: true, isTransactional: false))
				{
					await refresh();
					await unit.CompleteAsync(cancellationToken);
				}
				completed++;
			}
			catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
			{
				failed++;
				logger.LogError(ex, "Student dashboard preview refresh failed for tenant {TenantId}.", tenantId);
			}
		}

		return (completed, failed);
	}
}
