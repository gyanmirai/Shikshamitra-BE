using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Data;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.BackgroundWorkers;

public class AdmissionInquiryQualificationEmailWorker : AsyncPeriodicBackgroundWorkerBase
{
	public AdmissionInquiryQualificationEmailWorker(AbpAsyncTimer timer, IServiceScopeFactory scopes)
		: base(timer, scopes) => Timer.Period = 30_000;

	protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext context)
	{
		var provider = context.ServiceProvider;
		var units = provider.GetRequiredService<IUnitOfWorkManager>();
		var repository = provider.GetRequiredService<IAdmissionInquiryRepository>();
		const int batchSize = 200;
		var cutoff = DateTime.UtcNow;
		DateTime? afterDueAt = null;
		var afterId = Guid.Empty;
		// Use a fixed cutoff and keyset cursor. Processing can remove candidates from the due set.
		while (true)
		{
			List<AdmissionInquiry> rows;
			using (var read = units.Begin(requiresNew: true, isTransactional: false))
			using (provider.GetRequiredService<IDataFilter>().Disable<IMultiTenant>())
			{
				rows = await repository.GetDueEmailBatchAsync(cutoff, afterDueAt, afterId, batchSize);
				await read.CompleteAsync();
			}
			if (rows.Count == 0) break;
			afterDueAt = rows[^1].NextEmailDueAt;
			afterId = rows[^1].Id;
			foreach (var row in rows)
			{
				if (!row.TenantId.HasValue) continue;
				var now = DateTime.UtcNow;
				var qualificationDue = AdmissionInquiryQualificationEmailDispatcher.IsDue(row, now);
				var acknowledgementDue = AdmissionInquiryAcknowledgementEmailDispatcher.IsDue(row, now);
				if (!qualificationDue && !acknowledgementDue) continue;
				using var tenant = provider.GetRequiredService<ICurrentTenant>().Change(row.TenantId);
				if (acknowledgementDue)
				{
					try
					{
						await provider.GetRequiredService<AdmissionInquiryAcknowledgementEmailDispatcher>().DispatchAsync(row.Id);
					}
					catch (Exception)
					{
						provider.GetRequiredService<ILogger<AdmissionInquiryQualificationEmailWorker>>()
							.LogWarning("Acknowledgement email for inquiry {InquiryId} could not complete; its saved state will be checked again.", row.Id);
					}
				}
				if (qualificationDue)
				{
					try
					{
						await provider.GetRequiredService<AdmissionInquiryQualificationEmailDispatcher>().DispatchAsync(row.Id);
					}
					catch (Exception)
					{
						provider.GetRequiredService<ILogger<AdmissionInquiryQualificationEmailWorker>>()
							.LogWarning("Qualification email for inquiry {InquiryId} could not complete; its saved state will be checked again.", row.Id);
					}
				}
			}
			if (rows.Count < batchSize) break;
		}
	}
}
