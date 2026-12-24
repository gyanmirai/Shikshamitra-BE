using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.BackgroundWorkers;

public class LeaveYearEndSettlementPreviewWorker : AsyncPeriodicBackgroundWorkerBase
{
	private const int PageSize = 100;

	public LeaveYearEndSettlementPreviewWorker(AbpAsyncTimer timer, IServiceScopeFactory serviceScopeFactory)
		: base(timer, serviceScopeFactory)
	{
		Timer.Period = 6 * 60 * 60 * 1000;
	}

	protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext context)
	{
		var services = context.ServiceProvider;
		var token = context.CancellationToken;
		var logger = services.GetRequiredService<ILogger<LeaveYearEndSettlementPreviewWorker>>();
		var schools = services.GetRequiredService<IHostTenantQueryRepository>();
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var processed = 0;
		for (var offset = 0; ; offset += PageSize)
		{
			token.ThrowIfCancellationRequested();
			Guid[] tenantIds;
			using (var page = units.Begin(requiresNew: true, isTransactional: false))
			{
				var result = await schools.GetPageAsync(null, null, "name", offset, PageSize);
				tenantIds = result.Items.Select(x => x.Id).ToArray();
				await page.CompleteAsync(token);
			}

			foreach (var tenantId in tenantIds)
			{
				token.ThrowIfCancellationRequested();
				try
				{
					processed += await RefreshSchoolAsync(services, tenantId, logger, token);
				}
				catch (Exception error) when (!token.IsCancellationRequested)
				{
					logger.LogError("Leave preview selection failed for school {TenantId} ({ErrorType}).",
						tenantId, error.GetType().Name);
				}
			}
			if (tenantIds.Length < PageSize) break;
		}
		if (processed > 0)
			logger.LogInformation("Refreshed {Count} draft leave year-end settlement runs.", processed);
	}

	private static async Task<int> RefreshSchoolAsync(
		IServiceProvider services, Guid tenantId, ILogger logger, CancellationToken token)
	{
		var processed = 0;
		await using var scope = services.CreateAsyncScope();
		var school = scope.ServiceProvider;
		using var tenant = school.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = school.GetRequiredService<IUnitOfWorkManager>();
		var years = await SelectYearsAsync(school, token);
		foreach (var yearId in years)
		{
			token.ThrowIfCancellationRequested();
			try
			{
				using var refresh = units.Begin(requiresNew: true, isTransactional: true);
				await school.GetRequiredService<LeaveYearEndSettlementWorkflow>().PreviewAsync(yearId, summaryOnly: true);
				await refresh.CompleteAsync(token);
				processed++;
			}
			catch (Exception error) when (!token.IsCancellationRequested)
			{
				logger.LogError("Leave preview failed for school {TenantId}, year {YearId} ({ErrorType}).",
					tenantId, yearId, error.GetType().Name);
			}
		}
		return processed;
	}

	private static async Task<List<Guid>> SelectYearsAsync(IServiceProvider services, CancellationToken token)
	{
		using var selection = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var zone = (await services.GetRequiredService<HrAttendanceTimeZoneStore>().ReadAsync()).Zone
			?? throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		var today = TimeZoneInfo.ConvertTimeFromUtc(services.GetRequiredService<IClock>().Now.ToUniversalTime(), zone).Date;
		var years = await services.GetRequiredService<IAcademicYearRepository>().GetQueryableAsync();
		var runs = await services.GetRequiredService<IRepository<LeaveYearEndSettlementRun, Guid>>().GetQueryableAsync();
		var ids = await services.GetRequiredService<IAsyncQueryableExecuter>().ToListAsync(years
			.Where(year => year.EndDate.Date < today && !runs.Any(run =>
				run.AcademicYearId == year.Id && run.Status == LeaveYearEndSettlementRunStatus.Finalized))
			.OrderByDescending(year => year.EndDate)
			.ThenBy(year => year.Id)
			.Select(year => year.Id)
			.Take(3), token);
		await selection.CompleteAsync(token);
		return ids;
	}
}
