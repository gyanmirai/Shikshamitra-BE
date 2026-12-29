using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

[RemoteService(false)]
public partial class SalaryPaymentAppService(
	SalaryPaymentReader reader,
	ISalaryPaymentStateQuery states,
	SalarySlipAccessService access,
	Lazy<PayrollDocumentSchoolService> school,
	IRepository<PayslipDocument, Guid> documents,
	ISalarySlipRepository slips,
	ISalaryPaymentProtection protection,
	SalaryPaymentBatchReceipts receipts,
	IPayrollInputRevisionStore fence,
	Lazy<EmployeeBankAudit> bankAudit,
	Lazy<HrAuditWriter> audit) : ApplicationService, ISalaryPaymentAppService
{
	private SalaryPaymentPageReader Pages() =>
		new(reader, states, AsyncExecuter, UnitOfWorkManager, CurrentTenant.Id, CurrentUser.Id);

	public async Task<SalaryPaymentMonthDto> GetMonthAsync(string monthYear, SalaryPaymentQueryDto? input = null)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View);
		var month = SalarySlipMonthYearNormalizer.Normalize(monthYear);
		var page = await Pages().ReadAsync(month, input ?? new());
		return new SalaryPaymentMonthDto(month, await DescribeAsync(page.Rows), page.Total, page.Summary);
	}

	public async Task<SalaryPaymentSelectionDto> GetSelectionAsync(SalaryPaymentSelectionInput input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View);
		var month = SalarySlipMonthYearNormalizer.Normalize(input.MonthYear);
		var page = await Pages().ReadAsync(month, new SalaryPaymentQueryDto
		{
			Status = "unpaid", Search = input.Search, Filters = input.Filters
		}, input);
		return new SalaryPaymentSelectionDto(month, page.Total, await DescribeAsync(page.Rows));
	}

	private async Task<List<SalaryPaymentRowDto>> DescribeAsync(List<SalaryPaymentReader.Payslip> rows)
	{
		var canOpen = await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.Add);
		var canResolve = rows.Any(x => x.PaymentException is { Resolution: null }) && await MayReconcileAsync();
		return rows.Select(x =>
		{
			var item = x.PaymentException;
			var exception = item == null ? null : Describe(item, canResolve && !x.IsOwn && !x.CorrectionPending &&
				item.MayResolve(CurrentUser.Id!.Value, x.PaymentRecordedBy));
			return new SalaryPaymentRowDto(x.DocumentId, x.EmployeeId, x.EmployeeName, x.EmployeeCode, x.NetPay, x.IsPaid,
				x.PaidAt, x.PaymentReference, x.Bank.BankName, SalarySlipProjectionFormatting.MaskAccountNumber(x.Bank.Number), x.Bank.Ifsc)
			{
				SheetIssue = x.SheetIssue,
				CorrectionPending = x.CorrectionPending,
				IsOwnPayslip = x.IsOwn,
				BankDetailsChanged = x.BankDetailsChanged,
				BankRevision = x.BankRevision,
				PaymentException = exception,
				CanOpenException = canOpen && !x.IsOwn && !x.CorrectionPending && x.NetPay > 0 && item is not { Resolution: null }
			};
		}).ToList();
	}

	[UnitOfWork(true)]
	public virtual async Task<byte[]> CreateBankSheetAsync(CreateSalaryBankSheetDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.Add);
		// The sheet carries full account numbers, so it needs the same access as viewing them on a staff record.
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit);
		var month = SalarySlipMonthYearNormalizer.Normalize(input.MonthYear);
		await fence.LockAsync();
		var payslips = await reader.ReadSheetAsync(month);
		var selected = input.DocumentIds.ToHashSet();
		var included = payslips.Where(x => selected.Contains(x.DocumentId) && !x.IsPaid && x.SheetIssue is null).ToList();
		// Never drop someone the user chose to pay without telling them.
		SalaryBankReview.EnsureReviewed(input, included);
		var preparedAt = Clock.Now;
		var reference = $"SB-{month.Replace("-", "", StringComparison.Ordinal)}-{GuidGenerator.Create():N}"[..18].ToUpperInvariant();
		await bankAudit.Value.RecordBankSheetAsync(included.Select(x => (x.EmployeeId, x.DocumentId, x.BankDetailsChanged)).ToList(),
			FormatMonth(month), reference);
		return SalaryBankSheetWorkbook.Write(new SalaryBankSheetWorkbook.Details((await school.Value.ReadAsync()).Name, FormatMonth(month),
			reference, preparedAt), included, payslips.Where(x => !x.IsPaid && !selected.Contains(x.DocumentId)).ToList());
	}

	[UnitOfWork(true)]
	public virtual async Task<RecordSalaryPaymentsResultDto> RecordAsync(RecordSalaryPaymentsDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.Add);
		if (input.PaidAt == default || input.PaidAt.UtcDateTime > Clock.Now.ToUniversalTime())
			throw new BusinessException(HRErrorCodes.SalaryPaymentDateInvalid);
		var month = SalarySlipMonthYearNormalizer.Normalize(input.MonthYear);
		if (CurrentUser.Id is not { } actor || CurrentTenant.Id is not { } tenantId)
			throw new Volo.Abp.Authorization.AbpAuthorizationException();
		await fence.LockAsync();
		var ids = input.DocumentIds.Distinct().ToList();
		var staff = await access.GetIssuedHistoryEmployeesAsync();
		var issued = (await documents.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.MonthYear == month);
		var found = (await AsyncExecuter.ToListAsync(
			from document in issued
			join employee in staff on document.EmployeeId equals employee.Id
			where ids.Contains(document.Id)
			select new SalaryPaymentDocument(
				document.Id, document.SalarySlipId, document.EmployeeId, employee.FirstName, employee.LastName,
				employee.UserId == actor,
				!issued.Any(newer => newer.SalarySlipId == document.SalarySlipId && newer.Revision > document.Revision))))
			.ToDictionary(x => x.Id);
		var batch = receipts.Bind(tenantId, actor, month, input, found);
		var replay = await receipts.ReplayAsync(batch, found);
		if (replay != null) return replay;
		var slipIds = found.Values.Select(x => x.SalarySlipId).Distinct().ToList();
		var records = (await slips.GetListAsync(x => slipIds.Contains(x.Id) && x.TenantId == tenantId)).ToDictionary(x => x.Id);
		var pending = await reader.ReadPendingCorrectionsAsync(slipIds);
		var paid = new List<SalarySlip>();
		var results = ids.Select(id =>
		{
			if (!found.TryGetValue(id, out var document) || !records.TryGetValue(document.SalarySlipId, out var slip) ||
				slip.EmployeeId != document.EmployeeId)
				return new SalaryPaymentResultDto(id, null, SalaryPaymentOutcomes.NotAvailable);
			return new SalaryPaymentResultDto(id, document.Name,
				Record(slip, document.IsOwn, document.IsCurrent, pending.Contains(slip.Id)));
		}).ToList();
		if (paid.Count > 0)
		{
			await slips.UpdateManyAsync(paid);
			await audit.Value.WriteAsync(null, "salary_payment", input.IdempotencyKey, $"Salary payments for {FormatMonth(month)}", "recorded",
				$"{paid.Count} salary payments recorded as paid.",
				context: new { month, payslips = paid.Count, netPay = paid.Sum(x => x.NetSalary), paidAt = input.PaidAt });
		}
		await receipts.RecordAsync(batch, results);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return new RecordSalaryPaymentsResultDto(results);

		string Record(SalarySlip slip, bool isOwn, bool isCurrent, bool correctionPending)
		{
			if (isOwn) return SalaryPaymentOutcomes.OwnPayslip;
			if (!isCurrent) return SalaryPaymentOutcomes.Changed;
			if (slip.HasPendingPaymentException()) return SalaryPaymentOutcomes.ExceptionPending;
			if (slip.Status == SalarySlipStatus.Paid)
				return slip.PaymentRecordedBy == actor && slip.HasPayment(input.PaidAt, input.Reference, input.IdempotencyKey)
					? SalaryPaymentOutcomes.Recorded : SalaryPaymentOutcomes.AlreadyPaid;
			if (slip.Status != SalarySlipStatus.Finalized) return SalaryPaymentOutcomes.NotAvailable;
			if (correctionPending) return SalaryPaymentOutcomes.CorrectionPending;
			slip.RecordPayment(input.PaidAt, input.Reference, actor, input.IdempotencyKey);
			paid.Add(slip);
			return SalaryPaymentOutcomes.Recorded;
		}
	}

	private static string FormatMonth(string month) =>
		DateTime.ParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMMM yyyy", CultureInfo.InvariantCulture);
}
