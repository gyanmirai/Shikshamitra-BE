using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public class LeaveYearEndSettlementWorkflow(
	IRepository<LeaveYearEndSettlementRun, Guid> runRepository,
	IAcademicYearRepository academicYearRepository,
	LeaveSettlementQueries queries,
	LeaveSettlementReader reader,
	LeaveSettlementDraftStore draftStore,
	LeaveSettlementCalculator calculator,
	LeaveSettlementPoster poster,
	IPayrollInputRevisionStore payrollInputRevisionStore,
	IGuidGenerator guidGenerator,
	ICurrentTenant currentTenant,
	IClock clock,
	PayrollSelfActionGuard selfActionGuard) : ITransientDependency
{
	public async Task<LeaveYearEndSettlementRunDto> PreviewAsync(Guid academicYearId, bool summaryOnly = false)
	{
		await payrollInputRevisionStore.LockAsync();
		var sourceYear = await academicYearRepository.GetAsync(academicYearId);
		var targetYear = await queries.FindTargetAcademicYearAsync(sourceYear);
		var run = await queries.FindRunAsync(sourceYear.Id);
		if (run?.Status == LeaveYearEndSettlementRunStatus.Finalized)
		{
			return summaryOnly ? LeaveSettlementReview.MapSummary(run) : await reader.GetAsync(run.Id);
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

		var (draftItems, employees) = await draftStore.RefreshDraftRunAsync(run, sourceYear, targetYear, clock.Now, isNew);
		return summaryOnly ? LeaveSettlementReview.MapSummary(run) : LeaveSettlementReview.MapRun(run, draftItems, employees.ToDictionary(x => x.Id));
	}

	public async Task<LeaveYearEndSettlementRunDto> FinalizeAsync(Guid runId, string reviewToken, bool summaryOnly = false)
	{
		await payrollInputRevisionStore.LockAsync();
		var run = await queries.GetRunOrThrowAsync(runId);
		if (run.Status == LeaveYearEndSettlementRunStatus.Finalized)
		{
			return summaryOnly ? LeaveSettlementReview.MapSummary(run) : await reader.GetAsync(runId);
		}

		var reviewedItems = await queries.GetItemsAsync(run.Id);
		if (reviewedItems.Count == 0)
		{
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementReviewStale);
		}
		var storedToken = LeaveYearEndSettlementReviewToken.Create(run.Id, run.TargetAcademicYearId, reviewedItems);
		if (reviewToken != storedToken && reviewToken != LeaveSettlementReview.CreatePageReviewToken(run))
		{
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementReviewStale);
		}

		var sourceYear = await academicYearRepository.GetAsync(run.AcademicYearId);
		if (await queries.AwaitingYearEndAsync(sourceYear.EndDate, clock.Now))
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementTooEarly);

		var targetYear = await queries.FindTargetAcademicYearAsync(sourceYear);
		var employees = await queries.GetActiveEmployeesForYearEndAsync(sourceYear);
		var items = await calculator.BuildDraftItemsAsync(run, sourceYear, targetYear, employees, reviewedItems);
		if (items.Count == 0 || items.Any(x => x.HasIssues))
		{
			throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementFinalizeBlocked)
				.WithData("runId", run.Id);
		}

		LeaveSettlementReview.EnsureReviewed(run.Id, targetYear?.Id, items, storedToken);

		// Check the complete recalculated payout set under the payroll lock before posting any row.
		var recipients = items.Where(x => x.EncashedDays > 0m).Select(x => x.EmployeeId).ToArray();
		if (recipients.Length != 0)
			await selfActionGuard.EnsureIndependentAsync(recipients);

		await poster.PostAsync(run, items);
		items = await queries.GetItemsAsync(run.Id);
		run.MarkFinalized(clock.Now, items);
		await runRepository.UpdateAsync(run, autoSave: true);

		if (summaryOnly)
		{
			return LeaveSettlementReview.MapSummary(run);
		}

		var employeeLookup = await queries.GetEmployeeLookupAsync(items.Select(x => x.EmployeeId).ToHashSet());
		return LeaveSettlementReview.MapRun(run, items, employeeLookup);
	}
}
