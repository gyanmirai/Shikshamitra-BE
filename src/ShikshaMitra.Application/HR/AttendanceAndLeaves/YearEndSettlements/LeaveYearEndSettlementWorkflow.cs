using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public partial class LeaveYearEndSettlementWorkflow(
	IRepository<LeaveYearEndSettlementRun, Guid> runRepository,
	IRepository<LeaveYearEndSettlementItem, Guid> itemRepository,
	IAcademicYearRepository academicYearRepository,
	IEmployeeRepository employeeRepository,
	LeaveBalanceUnitService leaveBalanceUnitService,
	LeaveWorkCalendarUnitService leaveWorkCalendarUnitService,
	PayrollCompensationRevisionResolver compensationRevisionResolver,
	IRepository<PayrollRunItemSnapshot, Guid> payrollRunItemSnapshotRepository,
	HrPolicyResolver hrPolicyResolver,
	LeaveCarryForwardBalanceReader carryForwardBalanceReader,
	PayrollCalendarResolver payrollCalendarResolver,
	PayrollBasisPreviewResolver payrollBasisPreviewResolver,
	PayrollAdjustmentWorkflow payrollAdjustmentWorkflow,
	PayrollSnapshotRefresher payrollSnapshotRefresher,
	IPayrollInputRevisionStore payrollInputRevisionStore,
	IGuidGenerator guidGenerator,
	ICurrentTenant currentTenant,
	IClock clock,
	ICurrentUser currentUser,
	PayrollSelfActionGuard selfActionGuard,
	HrAttendanceTimeZoneStore timeZones,
	IAsyncQueryableExecuter asyncExecuter,
	IUnitOfWorkManager unitOfWorkManager) : ITransientDependency
{
	private const string LeaveEncashmentAdjustmentName = "Leave Encashment";

	public async Task<List<LeaveYearEndSettlementRunDto>> GetListAsync(Guid academicYearId)
	{
		var query = await runRepository.GetQueryableAsync();
		var runs = await asyncExecuter.ToListAsync(query
			.Where(x => x.AcademicYearId == academicYearId)
			.OrderByDescending(x => x.PreviewedAt));

		return runs.Select(MapSummary)
			.ToList();
	}

	public async Task<LeaveYearEndSettlementRunDto> GetAsync(Guid runId)
	{
		var run = await GetRunOrThrowAsync(runId);
		var items = await GetItemsAsync(run.Id);
		var employeeLookup = await GetEmployeeLookupAsync(items.Select(x => x.EmployeeId).ToHashSet());
		return MapRun(run, items, employeeLookup);
	}

	public async Task<LeaveYearEndSettlementRunDto> PreviewAsync(Guid academicYearId, bool summaryOnly = false)
	{
		await payrollInputRevisionStore.LockAsync();
		var sourceYear = await academicYearRepository.GetAsync(academicYearId);
		var targetYear = await FindTargetAcademicYearAsync(sourceYear);
		var run = await FindRunAsync(sourceYear.Id);
		if (run?.Status == LeaveYearEndSettlementRunStatus.Finalized)
		{
			return summaryOnly ? MapSummary(run) : await GetAsync(run.Id);
		}

		var isNew = run == null;
		run ??= new LeaveYearEndSettlementRun(
			guidGenerator.Create(),
			currentTenant.Id,
			sourceYear.Id,
			targetYear?.Id,
			clock.Now);

		if (run.Id == default)
		{
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementNotFound);
		}

		var (draftItems, employees) = await RefreshDraftRunAsync(run, sourceYear, targetYear, clock.Now, isNew);
		return summaryOnly ? MapSummary(run) : MapRun(run, draftItems, employees.ToDictionary(x => x.Id));
	}

	public async Task<LeaveYearEndSettlementRunDto> FinalizeAsync(Guid runId, string reviewToken, bool summaryOnly = false)
	{
		await payrollInputRevisionStore.LockAsync();
		var run = await GetRunOrThrowAsync(runId);
		if (run.Status == LeaveYearEndSettlementRunStatus.Finalized)
		{
			return summaryOnly ? MapSummary(run) : await GetAsync(runId);
		}

		var reviewedItems = await GetItemsAsync(run.Id);
		if (reviewedItems.Count == 0)
		{
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementReviewStale);
		}
		var storedToken = LeaveYearEndSettlementReviewToken.Create(run.Id, run.TargetAcademicYearId, reviewedItems);
		if (reviewToken != storedToken && reviewToken != CreatePageReviewToken(run))
		{
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementReviewStale);
		}

		var sourceYear = await academicYearRepository.GetAsync(run.AcademicYearId);
		if (await AwaitingYearEndAsync(sourceYear.EndDate))
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementTooEarly);

		var targetYear = await FindTargetAcademicYearAsync(sourceYear);
		var employees = await GetActiveEmployeesForYearEndAsync(sourceYear);
		var items = await BuildDraftItemsAsync(run, sourceYear, targetYear, employees, reviewedItems);
		if (items.Count == 0 || items.Any(x => x.HasIssues))
		{
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementFinalizeBlocked)
				.WithData("runId", run.Id);
		}

		EnsureReviewed(run.Id, targetYear?.Id, items, storedToken);

		// Check the complete recalculated payout set under the payroll lock before posting any row.
		var recipients = items.Where(x => x.EncashedDays > 0m).Select(x => x.EmployeeId).ToArray();
		if (recipients.Length != 0)
			await selfActionGuard.EnsureIndependentAsync(recipients);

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

		items = await GetItemsAsync(run.Id);
		run.MarkFinalized(clock.Now, items);
		await runRepository.UpdateAsync(run, autoSave: true);

		if (summaryOnly)
		{
			return MapSummary(run);
		}

		var employeeLookup = await GetEmployeeLookupAsync(items.Select(x => x.EmployeeId).ToHashSet());
		return MapRun(run, items, employeeLookup);
	}

	private async Task<bool> AwaitingYearEndAsync(DateTime endDate)
	{
		var zone = (await timeZones.ReadAsync()).Zone
			?? throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		var schoolToday = TimeZoneInfo.ConvertTimeFromUtc(clock.Now.ToUniversalTime(), zone).Date;
		return schoolToday <= endDate.Date;
	}
}
