using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

/// <summary>Reads the latest issued payslips of one month with the bank details needed to pay them.</summary>
public partial class SalaryPaymentReader(
	IRepository<PayslipDocument, Guid> documents,
	ISalarySlipRepository slips,
	IRepository<PayslipCorrection, Guid> corrections,
	IEmployeePayrollDetailsRepository bankDetails,
	ISalaryPaymentProtection protection,
	SalarySlipAccessService access,
	IAsyncQueryableExecuter query,
	Volo.Abp.Threading.ICancellationTokenProvider cancellation,
	ICurrentTenant tenant,
	ICurrentUser user) : ITransientDependency
{
	internal sealed record BankAccount(string? BankName, string? BranchName, string? Holder, string? Number, string? Ifsc);
	internal sealed record Payslip(Guid DocumentId, Guid EmployeeId, string EmployeeName, string? EmployeeCode, decimal NetPay,
		bool IsPaid, DateTimeOffset? PaidAt, string? PaymentReference, bool IsOwn, bool CorrectionPending, BankAccount Bank,
		string? SheetIssue, bool BankDetailsChanged)
	{
		public string? BankRevision { get; init; }
		public SalaryPaymentException? PaymentException { get; init; }
		public Guid? PaymentRecordedBy { get; init; }
	}

	internal sealed class Issued
	{
		public required PayslipDocument Document { get; init; }
		public required SalarySlip Slip { get; init; }
		public required string Name { get; init; }
		public string? Code { get; init; }
		public bool IsOwn { get; init; }
	}

	internal SalaryPaymentMaskedQuery Masked => new(bankDetails, corrections, protection, tenant, cancellation);

	internal async Task<IQueryable<Issued>> EligibleAsync(string month)
	{
		var staff = await access.GetIssuedHistoryEmployeesAsync();
		if (tenant.Id is not { } tenantId || user.Id is not { } actor)
			throw new Volo.Abp.Authorization.AbpAuthorizationException();
		var issued = (await documents.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.MonthYear == month);
		var finalized = (await slips.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.MonthYear == month &&
			(x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid));
		return from document in issued
			join slip in finalized on document.SalarySlipId equals slip.Id
			join employee in staff on document.EmployeeId equals employee.Id
			where document.EmployeeId == slip.EmployeeId &&
				!issued.Any(newer => newer.SalarySlipId == document.SalarySlipId && newer.Revision > document.Revision)
			orderby employee.FirstName, employee.LastName, document.Id
			select new Issued
			{
				Document = document, Slip = slip, Name = (employee.FirstName + " " + employee.LastName).Trim(),
				Code = employee.EmployeeCode, IsOwn = employee.UserId == actor
			};
	}

	internal async Task<List<Payslip>> ReadSheetAsync(string month) =>
		await ReadDetailsAsync((await EligibleAsync(month)).Where(x => x.Slip.Status != SalarySlipStatus.Paid));

	internal async Task<List<Payslip>> ReadDetailsAsync(IQueryable<Issued> issued)
	{
		var tenantId = tenant.Id!.Value;
		var actor = user.Id!.Value;
		var rows = await query.ToListAsync(issued.Select(x => new
		{
			x.Document.Id, SlipId = x.Slip.Id, x.Document.EmployeeId, x.Name, x.Code, x.IsOwn,
			x.Slip.NetSalary, x.Slip.Status, x.Slip.PaidAt, x.Slip.PaymentReference, x.Slip.PaymentRecordedBy,
			SlipProperties = x.Slip.ExtraProperties, IssuedProperties = x.Document.ExtraProperties
		}));
		if (rows.Count == 0) return [];

		var employeeIds = rows.Select(x => x.EmployeeId).ToList();
		var accounts = (await query.ToListAsync((await bankDetails.GetQueryableAsync())
				.Where(x => employeeIds.Contains(x.EmployeeId))
				.Select(x => new { x.EmployeeId, x.BankName, x.BranchName, x.AccountHolderName, x.AccountNumber, x.IfscCode })))
			.ToDictionary(x => x.EmployeeId, x => new BankAccount(Clean(x.BankName), Clean(x.BranchName),
				Clean(x.AccountHolderName), Clean(x.AccountNumber), Clean(x.IfscCode)?.ToUpperInvariant()));
		var pending = await ReadPendingCorrectionsAsync(rows.Select(x => x.SlipId).ToList());

		return rows.Select(row =>
		{
			var account = accounts.GetValueOrDefault(row.EmployeeId) ?? new BankAccount(null, null, null, null, null);
			var isPaid = row.Status == SalarySlipStatus.Paid;
			var correctionPending = pending.Contains(row.SlipId);
			var (item, confirmed) = SalarySlip.Settlement(row.SlipProperties);
			var issue = item is { Resolution: null } ? SalaryBankSheetIssues.ExceptionPending :
				isPaid ? null : FindSheetIssue(row.NetSalary, correctionPending, account);
			string Revision(Guid? reviewer, Guid? exceptionId) => protection.BankRevision(tenantId, row.Id, row.EmployeeId,
				reviewer, exceptionId, account.BankName, account.BranchName, account.Holder, account.Number, account.Ifsc);
			return new Payslip(row.Id, row.EmployeeId, row.Name, row.Code, row.NetSalary,
				isPaid, confirmed?.PaidAt ?? row.PaidAt, confirmed?.DisplayReference(tenantId, protection) ??
					SalaryPaymentException.MaskReference(row.PaymentReference), row.IsOwn, correctionPending, account, issue,
				!isPaid && SalaryBankReview.HasChanged(row.IssuedProperties, Revision(null, null)))
			{
				BankRevision = isPaid || issue != null ? null : Revision(actor, item?.Id),
				PaymentException = item,
				PaymentRecordedBy = row.PaymentRecordedBy
			};
		}).ToList();
	}

	internal static IQueryable<PayslipCorrection> Pending(IQueryable<PayslipCorrection> source) =>
		source.Where(x => x.Status == "DRAFT" || x.Status == "CALCULATED" || x.Status == "REVIEWED");

	internal async Task<HashSet<Guid>> ReadPendingCorrectionsAsync(List<Guid> slipIds) =>
		(await query.ToListAsync(Pending(await corrections.GetQueryableAsync())
			.Where(x => slipIds.Contains(x.SalarySlipId))
			.Select(x => x.SalarySlipId))).ToHashSet();

	internal static string? FindSheetIssue(decimal netPay, bool correctionPending, BankAccount account)
	{
		if (correctionPending) return SalaryBankSheetIssues.CorrectionPending;
		if (netPay <= 0) return SalaryBankSheetIssues.NothingToPay;
		if (account.Number is null && account.Ifsc is null) return SalaryBankSheetIssues.BankDetailsMissing;
		if (account.Number is null || !AccountNumberPattern().IsMatch(account.Number)) return SalaryBankSheetIssues.AccountNumberInvalid;
		if (account.Ifsc is null || !IfscPattern().IsMatch(account.Ifsc)) return SalaryBankSheetIssues.IfscInvalid;
		return account.Holder is null ? SalaryBankSheetIssues.AccountHolderMissing : null;
	}

	internal static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	[GeneratedRegex(@"\A[0-9]{8,20}\z")] private static partial Regex AccountNumberPattern();
	[GeneratedRegex(@"\A[A-Z]{4}0[A-Z0-9]{6}\z")] private static partial Regex IfscPattern();
}
