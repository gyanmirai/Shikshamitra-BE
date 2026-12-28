using System;
using System.Threading.Tasks;
using System.Linq;
using Volo.Abp.Linq;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Reports;

public class HrReportingRunCancellation(IServiceScopeFactory services) : ITransientDependency
{
	public async Task EnsureActiveAsync(HrReportRun run)
	{
		using var scope = services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(run.TenantId);
		using var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var runs = await scope.ServiceProvider.GetRequiredService<IRepository<HrReportRun, Guid>>().GetQueryableAsync();
		var active = await scope.ServiceProvider.GetRequiredService<IAsyncQueryableExecuter>().AnyAsync(
			runs.Where(x => x.Id == run.Id && x.Status == "Running" && x.AttemptId == run.AttemptId));
		if (!active) throw new BusinessException(HRErrorCodes.ReportRunTransitionInvalid);
		await uow.CompleteAsync();
	}
}