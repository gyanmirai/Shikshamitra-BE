using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public class LeaveSettlementDraftStore(
	IRepository<LeaveYearEndSettlementRun, Guid> runRepository,
	IRepository<LeaveYearEndSettlementItem, Guid> itemRepository,
	IUnitOfWorkManager unitOfWorkManager,
	LeaveSettlementQueries queries,
	LeaveSettlementCalculator calculator) : ITransientDependency
{
	internal async Task<(List<LeaveYearEndSettlementItem> Items, List<Employee> Employees)> RefreshDraftRunAsync(
		LeaveYearEndSettlementRun run,
		AcademicYear sourceYear,
		AcademicYear? targetYear,
		DateTime previewedAt,
		bool isNew)
	{
		if (isNew)
		{
			await runRepository.InsertAsync(run, autoSave: true);
		}

		var employees = await queries.GetActiveEmployeesForYearEndAsync(sourceYear);
		var existingItems = isNew ? [] : await queries.GetItemsAsync(run.Id);
		var draftItems = await calculator.BuildDraftItemsAsync(run, sourceYear, targetYear, employees, existingItems);
		await ReplaceDraftItemsAsync(existingItems, draftItems);
		run.Refresh(targetYear?.Id, previewedAt, draftItems);
		await runRepository.UpdateAsync(run, autoSave: true);
		return (draftItems, employees);
	}

	private async Task ReplaceDraftItemsAsync(
		IReadOnlyCollection<LeaveYearEndSettlementItem> existing,
		IReadOnlyCollection<LeaveYearEndSettlementItem> nextItems)
	{
		var existingIds = existing.Select(x => x.Id).ToHashSet();
		var nextIds = nextItems.Select(x => x.Id).ToHashSet();
		await itemRepository.DeleteManyAsync(existing.Where(x =>
			x.Status != LeaveYearEndSettlementItemStatus.Finalized && !nextIds.Contains(x.Id)));
		await itemRepository.UpdateManyAsync(nextItems.Where(x => existingIds.Contains(x.Id)));
		await itemRepository.InsertManyAsync(nextItems.Where(x => !existingIds.Contains(x.Id)));
		await unitOfWorkManager.Current!.SaveChangesAsync();
	}
}
