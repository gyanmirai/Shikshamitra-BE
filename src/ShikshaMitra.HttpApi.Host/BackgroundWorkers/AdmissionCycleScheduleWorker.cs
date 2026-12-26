using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Threading;

namespace ShikshaMitra.BackgroundWorkers;

public class AdmissionCycleScheduleWorker : AsyncPeriodicBackgroundWorkerBase
{
	public AdmissionCycleScheduleWorker(AbpAsyncTimer timer, IServiceScopeFactory serviceScopeFactory)
		: base(timer, serviceScopeFactory) => Timer.Period = 60 * 1000;

	protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext workerContext)
	{
		try
		{
			await workerContext.ServiceProvider.GetRequiredService<AdmissionCycleScheduleService>().ProcessDueAsync(DateTime.UtcNow);
		}
		catch (Exception exception)
		{
			workerContext.ServiceProvider.GetRequiredService<ILogger<AdmissionCycleScheduleWorker>>()
				.LogError(exception, "AdmissionCycleScheduleWorker failed to read due admission cycles.");
		}
	}
}
