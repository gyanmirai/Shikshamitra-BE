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
public class SalaryPaymentAppService(
	SalaryPaymentReader reader,
	SalarySlipAccessService access,
	Lazy<PayrollDocumentSchoolService> school,
	IRepository<PayslipDocument, Guid> documents,
	ISalarySlipRepository slips,
	IPayrollInputRevisionStore fence,
	Lazy<EmployeeBankAudit> bankAudit,
	Lazy<HrAuditWriter> audit) : ApplicationService, ISalaryPaymentAppService
{
	public async Task<SalaryPaymentMonthDto> GetMonthAsync(string monthYear)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View);
		var month = SalarySlipMonthYearNormalizer.Normalize(monthYear);
		return new SalaryPaymentMonthDto(month, (await reader.ReadAsync(month)).Select(x =>
			new SalaryPaymentRowDto(x.DocumentId, x.EmployeeId, x.EmployeeName, x.EmployeeCode, x.NetPay, x.IsPaid, x.PaidAt,
				x.PaymentReference, x.Bank.BankName, SalarySlipProjectionFormatting.MaskAccountNumber(x.Bank.Number), x.Bank.Ifsc)
			{
				SheetIssue = x.SheetIssue,
				CorrectionPending = x.CorrectionPending,
				IsOwnPayslip = x.IsOwn,
				BankDetailsChanged = x.BankDetailsChanged
			}).ToList());
	}

	[UnitOfWork(true)]
	public virtual async Task<byte[]> CreateBankSheetAsync(CreateSalaryBankSheetDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.Add);
		// The sheet carries full account numbers, so it needs the same access as viewing them on a staff record.
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit);
		var month = SalarySlipMonthYearNormalizer.Normalize(input.MonthYear);
		var payslips = await reader.ReadAsync(month);
		var selected = input.DocumentIds.ToHashSet();
		var included = payslips.Where(x => selected.Contains(x.DocumentId) && !x.IsPaid && x.SheetIssue is null).ToList();
		// Never drop someone the user chose to pay without telling them.
		if (included.Count != selected.Count) throw new BusinessException(HRErrorCodes.SalaryBankSheetChanged);
		var preparedAt = Clock.Now;
		var reference = $"SB-{month.Replace("-", "", StringComparison.Ordinal)}-{GuidGenerator.Create():N}"[..18].ToUpperInvariant();
		await bankAudit.Value.RecordBankSheetAsync(included.Select(x => x.EmployeeId).ToList(), FormatMonth(month), reference);
		return SalaryBankSheetWorkbook.Write(new SalaryBankSheetWorkbook.Details((await school.Value.ReadAsync()).Name, FormatMonth(month),
			reference, preparedAt), included, payslips.Where(x => !x.IsPaid && !selected.Contains(x.DocumentId)).ToList());
	}

	[UnitOfWork(true)]
	public virtual async Task<RecordSalaryPaymentsResultDto> RecordAsync(RecordSalaryPaymentsDto input)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.Add);
		if (input.PaidAt.UtcDateTime > Clock.Now.ToUniversalTime())
			throw new BusinessException(HRErrorCodes.SalaryPaymentDateInvalid);
		var month = SalarySlipMonthYearNormalizer.Normalize(input.MonthYear);
		var actor = CurrentUser.Id ?? Guid.Empty;
		await fence.LockAsync();
		var ids = input.DocumentIds.Distinct().ToList();
		var tenantId = CurrentTenant.Id;
		var staff = await access.GetIssuedHistoryEmployeesAsync();
		var issued = (await documents.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.MonthYear == month);
		var found = (await AsyncExecuter.ToListAsync(
			from document in issued
			join employee in staff on document.EmployeeId equals employee.Id
			where ids.Contains(document.Id)
			select new
			{
				document.Id, document.SalarySlipId, document.EmployeeId, employee.FirstName, employee.LastName,
				IsOwn = employee.UserId == actor,
				IsCurrent = !issued.Any(newer => newer.SalarySlipId == document.SalarySlipId && newer.Revision > document.Revision)
			})).ToDictionary(x => x.Id);
		var slipIds = found.Values.Select(x => x.SalarySlipId).Distinct().ToList();
		var records = (await slips.GetListAsync(x => slipIds.Contains(x.Id) && x.TenantId == tenantId)).ToDictionary(x => x.Id);
		var pending = await reader.ReadPendingCorrectionsAsync(slipIds);
		var paid = new List<SalarySlip>();
		var results = ids.Select(id =>
		{
			if (!found.TryGetValue(id, out var document) || !records.TryGetValue(document.SalarySlipId, out var slip) ||
				slip.EmployeeId != document.EmployeeId)
				return new SalaryPaymentResultDto(id, null, SalaryPaymentOutcomes.NotAvailable);
			return new SalaryPaymentResultDto(id, $"{document.FirstName} {document.LastName}".Trim(),
				Record(slip, document.IsOwn, document.IsCurrent, pending.Contains(slip.Id)));
		}).ToList();
		if (paid.Count > 0)
		{
			await slips.UpdateManyAsync(paid);
			await audit.Value.WriteAsync(null, "salary_payment", input.IdempotencyKey, $"Salary payments for {FormatMonth(month)}", "recorded",
				$"{paid.Count} salary payments recorded as paid.",
				context: new { month, payslips = paid.Count, netPay = paid.Sum(x => x.NetSalary), paidAt = input.PaidAt });
			await CurrentUnitOfWork!.SaveChangesAsync();
		}
		return new RecordSalaryPaymentsResultDto(results);

		string Record(SalarySlip slip, bool isOwn, bool isCurrent, bool correctionPending)
		{
			if (isOwn) return SalaryPaymentOutcomes.OwnPayslip;
			if (!isCurrent) return SalaryPaymentOutcomes.Changed;
			if (slip.Status == SalarySlipStatus.Paid)
				return slip.HasPayment(input.PaidAt, input.Reference, input.IdempotencyKey)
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
