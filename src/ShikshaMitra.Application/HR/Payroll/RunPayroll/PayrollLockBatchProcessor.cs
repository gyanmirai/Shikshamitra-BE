using ShikshaMitra.HR.Notifications;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollLockBatchProcessor(
	ISalarySlipRepository salarySlipRepository,
	IRepository<PayrollRunItemSnapshot, Guid> payrollRunItemSnapshotRepository,
	SalarySlipManager salarySlipManager,
	PayslipIssuanceService issuance,
	IUnitOfWorkManager unitOfWorkManager,
	HrNotificationCapture notifications,
	ILogger<PayrollLockBatchProcessor> logger)
	: ITransientDependency
{
	private const int DefaultBatchSize = 50;
	private const int MaxBatchSize = 100;

	internal async Task<PayrollLockBatchResult> ProcessAsync(
		IReadOnlyList<PayrollTargetEmployee> employees,
		IReadOnlyDictionary<Guid, PayrollRunItemSnapshot> snapshotByEmployee,
		string month,
		PayrollExpenseLink expense,
		bool requireAll = false)
	{
		logger.LogInformation(
			"Generating salary slips from reviewed payroll snapshots for {ProcessCount} staff",
			employees.Count);

		using var employeeReadBatch = await issuance.BeginEmployeeReadBatchAsync(employees.Select(x => x.Id).ToList());
		var result = new PayrollLockBatchResult();
		var batchSize = Math.Min(DefaultBatchSize, MaxBatchSize);

		for (int i = 0; i < employees.Count; i += batchSize)
		{
			var batch = employees.Skip(i).Take(batchSize).ToList();
			var batchNum = (i / batchSize) + 1;
			var totalBatches = (int)Math.Ceiling((double)employees.Count / batchSize);

			logger.LogInformation(
				"Processing batch {BatchNum}/{TotalBatches} with {Count} staff",
				batchNum, totalBatches, batch.Count);

			foreach (var employee in batch)
			{
				await ProcessEmployeeAsync(employee, snapshotByEmployee[employee.Id], expense, result, requireAll);
			}

			await SaveBatchAsync(batchNum, totalBatches, month, result);
		}

		await notifications.PayslipsIssuedAsync(result.Outcomes.Where(x => x.Document != null)
			.ToDictionary(x => x.EmployeeId, x => x.Document!.Id));
		return result;
	}

	private async Task ProcessEmployeeAsync(
		PayrollTargetEmployee employee,
		PayrollRunItemSnapshot snapshot,
		PayrollExpenseLink expense,
		PayrollLockBatchResult result,
		bool requireAll)
	{
		var persistenceStarted = false;
		try
		{
			var earningLineItems = PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshot.EarningComponentsJson);
			var deductionLineItems = PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshot.DeductionComponentsJson);
			var employerContributionLineItems = PayrollSnapshotComponentParser.BuildSalarySlipLineItems(snapshot.EmployerContributionsJson);
			PayrollSnapshotTotalGuard.EnsureMatchesLineItems(snapshot, earningLineItems, deductionLineItems);
			var dayCalculationMode = PayrollRunRules.ParseDayCalculationMode(snapshot.DayCalculationMode);

			persistenceStarted = true;
			var salarySlip = await salarySlipManager.GenerateOrGetSalarySlipFromSnapshotAsync(
				snapshot,
				earningLineItems,
				deductionLineItems,
				employerContributionLineItems,
				dayCalculationMode);

			if (salarySlip.Status is SalarySlipStatus.Finalized or SalarySlipStatus.Paid)
			{
				if (requireAll) throw new BusinessException(HRErrorCodes.PayrollAlreadyLocked);
				result.RecordSkipped(employee.Id);
				snapshot.MarkLocked();
				await payrollRunItemSnapshotRepository.UpdateAsync(snapshot, autoSave: false);
				return;
			}

			var document = await issuance.IssueAsync(salarySlip, fromPayrollLock: true, snapshotEvidence: snapshot);
			salarySlip.LinkPayrollExpense(expense.ExpenseId, expense.BankAccountId);
			salarySlip.FinalizeSlip();
			await salarySlipRepository.UpdateAsync(salarySlip, autoSave: false);
			result.RecordGenerated(employee.Id, PayrollReceiptDocument.From(document));
			snapshot.MarkLocked();
			await payrollRunItemSnapshotRepository.UpdateAsync(snapshot, autoSave: false);
		}
		catch (BusinessException bex)
		{
			// A caught exception must never commit a partially created document, slip or delivery intent.
			// Known pre-write validation failures can still be reported per employee.
			if (requireAll || persistenceStarted) throw;
			logger.LogWarning(bex, "Pre-issuance validation failed: {ErrorCode}", bex.Code);

			result.RecordFailure(employee.Id, employee.EmployeeCode, employee.EmployeeName, "Review the payroll row and refresh its preview.");
		}
		catch (Exception ex)
		{
			if (requireAll || persistenceStarted) throw;
			logger.LogError(ex, "Pre-issuance preparation failed");

			result.RecordFailure(employee.Id, employee.EmployeeCode, employee.EmployeeName, "Payroll preparation failed. Contact support if it persists.");
		}
	}

	private async Task SaveBatchAsync(
		int batchNum,
		int totalBatches,
		string month,
		PayrollLockBatchResult result)
	{
		try
		{
			await unitOfWorkManager.Current!.SaveChangesAsync();
			logger.LogInformation(
				"Batch {BatchNum}/{TotalBatches} saved successfully. Generated: {Generated}, Skipped: {Skipped}, Failed: {Failed}",
				batchNum, totalBatches, result.GeneratedCount, result.SkippedCount, result.FailedCount);
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Error saving batch {BatchNum}. Rolling back batch changes.", batchNum);
			throw new BusinessException(HRErrorCodes.PayrollBatchSaveFailed)
				.WithData("batchNumber", batchNum)
				.WithData("totalBatches", totalBatches)
				.WithData("month", month);
		}
	}
}

internal sealed record PayrollExpenseLink(Guid ExpenseId, Guid BankAccountId);
