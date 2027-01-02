using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Application.Communication;

public sealed record AnnouncementEmailDeliveryArgs(Guid TenantId, Guid AnnouncementId, Guid AttemptId,
	string? Subject, string Body, string? LinkUrl, string LanguageCode, bool IncludeDocuments, Guid? RequestedBy = null, string? HtmlBody = null);

public sealed record AnnouncementEmailDeliveryReference(Guid TenantId, Guid AnnouncementId, Guid AttemptId, int AttemptNumber = 1);

public sealed record AnnouncementEmailBatchArgs(AnnouncementEmailDeliveryReference[] Deliveries)
{
	public const int BatchSize = 20;

	internal static IEnumerable<AnnouncementEmailBatchArgs> CreateBatches(IEnumerable<AnnouncementEmailDeliveryReference> deliveries) =>
		deliveries.Chunk(BatchSize).Select(batch => new AnnouncementEmailBatchArgs(batch));
}

public sealed class AnnouncementEmailBatchJob(IServiceScopeFactory scopes)
	: AsyncBackgroundJob<AnnouncementEmailBatchArgs>, ITransientDependency
{
	internal const int MaxParallelSends = 5;

	public override Task ExecuteAsync(AnnouncementEmailBatchArgs args) => DispatchBatchesAsync(args.Deliveries, DispatchAsync);

	internal static async Task DispatchBatchesAsync(IEnumerable<AnnouncementEmailDeliveryReference> deliveries,
		Func<AnnouncementEmailDeliveryReference, Task> dispatch)
	{
		using var concurrency = new SemaphoreSlim(MaxParallelSends);
		foreach (var batch in AnnouncementEmailBatchArgs.CreateBatches(deliveries.Distinct()))
			await Task.WhenAll(batch.Deliveries.Select(async reference =>
			{
				await concurrency.WaitAsync();
				try
				{
					await dispatch(reference);
				}
				finally
				{
					concurrency.Release();
				}
			}));
	}

	private async Task DispatchAsync(AnnouncementEmailDeliveryReference args)
	{
		await using var scope = scopes.CreateAsyncScope();
		var services = scope.ServiceProvider;
		using var school = services.GetRequiredService<ICurrentTenant>().Change(args.TenantId);
		await services.GetRequiredService<CommunicationAppService>().DispatchAnnouncementEmailAsync(args);
	}
}

// Existing single-recipient jobs remain executable after upgrading the worker.
public sealed class AnnouncementEmailDeliveryJob(CommunicationAppService announcements, ICurrentTenant tenant)
	: AsyncBackgroundJob<AnnouncementEmailDeliveryArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(AnnouncementEmailDeliveryArgs args)
	{
		using var school = tenant.Change(args.TenantId);
		await announcements.DispatchAnnouncementEmailAsync(new AnnouncementEmailDeliveryReference(args.TenantId, args.AnnouncementId,
			args.AttemptId), args);
	}
}
