using System;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Users;
using Volo.Abp.Authorization;
using Volo.Abp.Guids;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Employees.Payroll;

public class EmployeeBankAudit(HrAuditWriter audit, IPayrollInputRevisionStore fence, ICurrentUser user, IGuidGenerator ids) : ITransientDependency
{
	internal sealed class Before(EmployeePayrollDetails? details)
	{
		internal readonly string? AccountNumber = details?.AccountNumber;
		internal readonly string? AccountHolder = details?.AccountHolderName;
		internal readonly string? Bank = details?.BankName;
		internal readonly string? Branch = details?.BranchName;
		internal readonly string? RoutingCode = details?.IfscCode;
	}

	internal Task RecordRevealAsync(Guid employeeId) =>
		audit.WriteAsync(null, "employee_bank", employeeId, "Staff bank account", "revealed",
			"Staff bank account number viewed.");

	internal async Task RecordBankSheetAsync(IReadOnlyList<(Guid EmployeeId, Guid DocumentId, bool Changed)> rows,
		string month, string reference)
	{
		foreach (var row in rows)
			await audit.WriteAsync(null, "employee_bank", row.EmployeeId, "Staff bank account", "revealed",
				$"Staff bank account number included in the {month} salary bank sheet.",
				context: new { row.DocumentId, changedDetailsConfirmed = row.Changed }, correlationId: reference);
	}

	private sealed record Proposal(Guid EmployeeId, Guid RequestId, Guid Maker, BankDetailsContract Proposed);

	private static Proposal Read(EmployeePayrollDetails details)
	{
		if (details.PendingBankChange == null ||
			JsonSerializer.Deserialize<Proposal>(details.PendingBankChange) is not { } request ||
			request.EmployeeId != details.EmployeeId || request.RequestId != details.BankReviewVersion)
			throw new BusinessException("HR:Payroll:BankReviewChanged");
		return request;
	}

	internal PayrollBankReview Review(EmployeePayrollDetails details)
	{
		var request = Read(details);
		return new(request.RequestId, request.Maker == user.GetId(), request.Proposed);
	}

	internal Task LockAsync() => fence.LockSchoolAsync();

	internal async Task RecordAsync(Guid employeeId, Before before, EmployeePayrollDetails after)
	{
		if (Changes(before, after).Count == 0) return;
		var proposed = new BankDetailsContract
		{
			AccountNumber = after.AccountNumber, AccountHolderName = after.AccountHolderName,
			BankName = after.BankName, BranchName = after.BranchName, IfscCode = after.IfscCode
		};
		if (!new BankDetailsContractValidator().Validate(proposed).IsValid)
			throw new BusinessException("HR:Payroll:InvalidBankChange");
		after.UpdateDetails(before.Bank, before.Branch, before.AccountHolder, before.AccountNumber, before.RoutingCode,
			after.PfRule, after.EpfNumber, after.UanNumber, after.PunchId, after.TotalWorkingHourPerMonth);
		var maker = user.GetId();
		if (after.PendingBankChange != null)
		{
			var existing = Read(after);
			if (existing.Maker == maker && JsonSerializer.Serialize(existing.Proposed) == JsonSerializer.Serialize(proposed)) return;
			throw new BusinessException("HR:Payroll:BankReviewPending");
		}
		var id = ids.Create();
		after.SetBankReview(id, JsonSerializer.Serialize(new Proposal(employeeId, id, maker, proposed)));
		await audit.WriteAsync(null, "employee_bank", employeeId, "Staff bank account", "submitted",
			"Staff bank details submitted for review.", correlationId: id.ToString());
	}

	internal async Task ResolveAsync(EmployeePayrollDetails details, Guid requestId, bool approve)
	{
		var request = Read(details);
		if (request.RequestId != requestId) throw new BusinessException("HR:Payroll:BankReviewChanged");
		if (approve && request.Maker == user.GetId()) throw new AbpAuthorizationException();
		var before = new Before(details);
		var bank = request.Proposed;
		if (approve)
			details.UpdateDetails(bank.BankName, bank.BranchName, bank.AccountHolderName, bank.AccountNumber, bank.IfscCode,
				details.PfRule, details.EpfNumber, details.UanNumber, details.PunchId, details.TotalWorkingHourPerMonth);
		details.SetBankReview(ids.Create(), null);
		await audit.WriteAsync(null, "employee_bank", details.EmployeeId, "Staff bank account",
			approve ? "updated" : "cancelled",
			approve ? "Staff bank details approved and changed." : "Staff bank change cancelled.",
			changedFields: Changes(before, details), correlationId: requestId.ToString());
	}

	private static List<HrAuditChangedFieldDto> Changes(Before before, EmployeePayrollDetails after)
	{
		var changes = new List<HrAuditChangedFieldDto>();
		if (before.AccountNumber != after.AccountNumber)
			changes.Add(new HrAuditChangedFieldDto
			{
				Field = "accountNumber",
				OldValue = SalarySlipProjectionFormatting.MaskAccountNumber(before.AccountNumber),
				NewValue = SalarySlipProjectionFormatting.MaskAccountNumber(after.AccountNumber)
			});

		// Other fields record the fact of a change only. Never serialize the input.
		if (before.AccountHolder != after.AccountHolderName) changes.Add(new() { Field = "accountHolderName" });
		if (before.Bank != after.BankName) changes.Add(new() { Field = "bankName" });
		if (before.Branch != after.BranchName) changes.Add(new() { Field = "branchName" });
		if (before.RoutingCode != after.IfscCode) changes.Add(new() { Field = "ifscCode" });
		return changes;
	}
}
