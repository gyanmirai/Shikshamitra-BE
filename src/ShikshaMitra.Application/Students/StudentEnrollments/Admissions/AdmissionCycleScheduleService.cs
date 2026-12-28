using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionCycleScheduleService(IRepository<AdmissionCycle, Guid> cycles,
	IRepository<AdmissionCycleHistory, Guid> histories, IRepository<AcademicYear, Guid> academicYears,
	IDataFilter dataFilter, ICurrentTenant currentTenant, IUnitOfWorkManager units,
	IAsyncQueryableExecuter executor, ILogger<AdmissionCycleScheduleService> logger) : ITransientDependency
{
	public async Task ProcessDueAsync(DateTime now)
	{
		(Guid Id, Guid? TenantId)[] due;
		using (var read = units.Begin(requiresNew: true, isTransactional: false))
		using (dataFilter.Disable<IMultiTenant>())
		{
			var rows = await executor.ToListAsync((await cycles.GetQueryableAsync()).Where(x =>
				(x.Status == AdmissionCycleStatus.Draft && x.ScheduledPublishAt.HasValue && x.ScheduledPublishAt <= now) ||
				(x.Status == AdmissionCycleStatus.Published && x.ScheduledCloseAt.HasValue && x.ScheduledCloseAt <= now))
				.OrderBy(x => x.CreationTime).ThenBy(x => x.Id).Select(x => new { x.Id, x.TenantId }));
			due = rows.Select(x => (x.Id, x.TenantId)).ToArray();
			await read.CompleteAsync();
		}
		foreach (var item in due)
		{
			try
			{
				using var tenantScope = currentTenant.Change(item.TenantId);
				using var work = units.Begin(requiresNew: true, isTransactional: true);
				var cycle = await cycles.FindAsync(x => x.Id == item.Id && x.TenantId == item.TenantId);
				if (cycle == null) continue;
				await ApplyDueAsync(cycle, now);
				await work.CompleteAsync();
			}
			catch (Exception error)
			{
				logger.LogError(error, "Scheduled lifecycle action failed for admission cycle {AdmissionCycleId} in tenant {TenantId}.", item.Id, item.TenantId);
			}
		}
	}

	private async Task ApplyDueAsync(AdmissionCycle cycle, DateTime now)
	{
		var previous = cycle.Status;
		var action = AdmissionCycleHistoryAction.Published;
		var description = "Admission cycle published automatically by its schedule.";
		var reason = "Scheduled lifecycle action";
		if (cycle.Status == AdmissionCycleStatus.Draft && cycle.ScheduledPublishAt.HasValue && cycle.ScheduledPublishAt <= now)
		{
			if (!await academicYears.AnyAsync(year => year.Id == cycle.AcademicYearId && year.TenantId == cycle.TenantId) ||
				cycle.EndDate.Date < AdmissionCycleWindowEvaluator.GetInstitutionDate(now))
			{
				cycle.SetSchedule(null, null);
				action = AdmissionCycleHistoryAction.ScheduleChanged;
				description = "Scheduled publication was cancelled because the cycle was no longer publish-ready.";
				reason = "Academic Year unavailable or application window ended";
				logger.LogWarning("Cancelled scheduled publication for admission cycle {AdmissionCycleId} because it was not publish-ready.", cycle.Id);
			}
			else cycle.Publish(null, now);
		}
		else if (cycle.Status == AdmissionCycleStatus.Published && cycle.ScheduledCloseAt.HasValue && cycle.ScheduledCloseAt <= now)
		{
			cycle.Close(null, now);
			action = AdmissionCycleHistoryAction.Closed;
			description = "Admission cycle closed automatically by its schedule.";
		}
		else return;
		await cycles.UpdateAsync(cycle, autoSave: false);
		await histories.InsertAsync(new AdmissionCycleHistory(Guid.NewGuid(), cycle.TenantId, cycle.Id,
			action, previous, cycle.Status, description, reason, now), autoSave: false);
	}
}
