using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Students.Records;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Threading;

namespace ShikshaMitra.BackgroundWorkers;

public class StudentRecordReportRetentionWorker : AsyncPeriodicBackgroundWorkerBase
{
	public StudentRecordReportRetentionWorker(AbpAsyncTimer timer, IServiceScopeFactory scopes) : base(timer, scopes) => Timer.Period = 60 * 60 * 1000;
	protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext context)
	{
		var provider = context.ServiceProvider;
		foreach (var school in await provider.GetRequiredService<ITenantRepository>().GetListAsync())
		{
			try
			{
				using var tenant = provider.GetRequiredService<ICurrentTenant>().Change(school.Id);
				await provider.GetRequiredService<StudentRecordReportRetentionService>().PurgeAsync(DateTimeOffset.UtcNow);
			}
			catch (Exception error) { provider.GetRequiredService<ILogger<StudentRecordReportRetentionWorker>>().LogWarning(error, "Student report retention failed for tenant {TenantId}", school.Id); }
		}
	}
}
