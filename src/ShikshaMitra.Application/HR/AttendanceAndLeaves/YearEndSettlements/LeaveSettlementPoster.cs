using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

/// <summary>Post reviewed payroll adjustments and refresh each affected month within the settlement transaction.</summary>
public class LeaveSettlementPoster(
	IRepository<LeaveYearEndSettlementItem, Guid> itemRepository,
	PayrollAdjustmentWorkflow payrollAdjustmentWorkflow,
	PayrollSnapshotRefresher payrollSnapshotRefresher,
	IUnitOfWorkManager unitOfWorkManager) : ITransientDependency
{
	private const string LeaveEncashmentAdjustmentName = "Leave Encashment";

	internal async Task PostAsync(LeaveYearEndSettlementRun run, IReadOnlyList<LeaveYearEndSettlementItem> items)
	{
		var refreshedPayrollKeys = new Dictionary<string, HashSet<Guid>>();
		foreach (var item in items)
		{
			Guid? adjustmentId = null;
			if (item.EncashedDays > 0m && !string.IsNullOrWhiteSpace(item.PayrollMonth))
			{
				var adjustment = await payrollAdjustmentWorkflow.UpsertSystemGeneratedAsync(
					item.PayrollMonth,
					item.EmployeeId,
					LeaveEncashmentAdjustmentName,
					item.Amount,
					isEarning: true,
					reason: $"Year-end leave encashment for {item.EncashedDays:0.##} days",
					description: $"Academic year leave settlement {run.AcademicYearId}",
					PayrollAdjustmentSourceTypes.LeaveYearEndEncashment,
					item.Id);
				adjustmentId = adjustment.Id;

				if (!refreshedPayrollKeys.TryGetValue(item.PayrollMonth, out var employeeIds))
				{
					employeeIds = new HashSet<Guid>();
					refreshedPayrollKeys[item.PayrollMonth] = employeeIds;
				}

				employeeIds.Add(item.EmployeeId);
			}

			item.MarkFinalized(adjustmentId);
			await itemRepository.UpdateAsync(item, autoSave: false);
		}

		await unitOfWorkManager.Current!.SaveChangesAsync();
		foreach (var (monthYear, employeeIds) in refreshedPayrollKeys)
		{
			var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(monthYear);
			await payrollSnapshotRefresher.RefreshForEmployeeIdsAsync(
				internalMonthYear,
				year,
				month,
				null,
				employeeIds,
				preserveReviewedSnapshots: false,
				enforceUserScope: false);
		}
	}
}
