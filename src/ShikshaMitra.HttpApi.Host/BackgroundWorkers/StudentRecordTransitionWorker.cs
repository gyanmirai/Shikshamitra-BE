using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Data;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.BackgroundWorkers;

public class StudentRecordTransitionWorker : AsyncPeriodicBackgroundWorkerBase
{
	public StudentRecordTransitionWorker(AbpAsyncTimer timer, IServiceScopeFactory scopes) : base(timer, scopes) => Timer.Period = 60 * 1000;
	protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext context)
	{
		var provider = context.ServiceProvider;
		var reader = provider.GetRequiredService<IStudentRecordTransitionDueReader>();
		var uows = provider.GetRequiredService<IUnitOfWorkManager>();
		List<StudentRecordTransitionDueItem> due;
		using (var read = uows.Begin(requiresNew: true, isTransactional: false))
		using (provider.GetRequiredService<IDataFilter>().Disable<IMultiTenant>())
		{
			var today = DateTime.SpecifyKind(AdmissionCycleWindowEvaluator.GetInstitutionDate(provider.GetRequiredService<IClock>().Now), DateTimeKind.Utc);
			due = await reader.GetDueAsync(today, 100); await read.CompleteAsync();
		}
		foreach (var item in due)
		{
			try
			{
				using var tenant = provider.GetRequiredService<ICurrentTenant>().Change(item.TenantId);
				await provider.GetRequiredService<StudentRecordTransitionApplication>().ApplyAsRecordedActorAsync(item.Id, retryException: false);
			}
			catch (Exception error) { provider.GetRequiredService<ILogger<StudentRecordTransitionWorker>>().LogError(error, "Scheduled student transition {Id} failed.", item.Id); }
		}
	}
}
