using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Domain.Repositories;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Uow;
using Reconciliation = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Accounts_Reconciliation;
using Payslips = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

public partial class SalaryPaymentAppService
{
	[UnitOfWork(true)]
	public virtual async Task<SalaryPaymentExceptionDto> OpenExceptionAsync(OpenSalaryPaymentExceptionDto input)
	{
		await AuthorizationService.CheckAsync(Payslips.View);
		await AuthorizationService.CheckAsync(Payslips.Add);
		var slip = await LoadSettlementAsync(input.DocumentId);
		var (item, changed) = slip.OpenPaymentException(GuidGenerator.Create(), input.DocumentId, input.IdempotencyKey,
			CurrentUser.Id!.Value, Clock.Now.ToUniversalTime(), input.Kind, input.Reason, protection);
		if (changed) await SaveSettlementAsync(slip, item, input.IdempotencyKey, "opened");
		return Describe(item, false);
	}

	[UnitOfWork(true)]
	public virtual async Task<SalaryPaymentExceptionDto> ResolveExceptionAsync(Guid id, ResolveSalaryPaymentExceptionDto input)
	{
		await AuthorizationService.CheckAsync(Payslips.View);
		await AuthorizationService.CheckAsync(Reconciliation.View);
		await AuthorizationService.CheckAsync(Reconciliation.Add);
		var slip = await LoadSettlementAsync(input.DocumentId);
		var (item, changed) = slip.ResolvePaymentException(id, input.DocumentId, input.IdempotencyKey,
			CurrentUser.Id!.Value, Clock.Now.ToUniversalTime(), input.Resolution, input.ResolutionNote, input.Reference, input.PaidAt, protection);
		if (changed) await SaveSettlementAsync(slip, item, input.IdempotencyKey, "resolved");
		return Describe(item, false);
	}

	private async Task<SalarySlip> LoadSettlementAsync(Guid documentId)
	{
		if (CurrentTenant.Id is not { } school || CurrentUser.Id is null)
			throw new Volo.Abp.Authorization.AbpAuthorizationException();
		await fence.LockAsync();
		var issued = (await documents.GetQueryableAsync()).Where(x => x.TenantId == school);
		var document = await AsyncExecuter.SingleOrDefaultAsync(issued
			.Where(x => x.Id == documentId && !issued.Any(y => y.SalarySlipId == x.SalarySlipId && y.Revision > x.Revision))
			.Select(x => new { x.SalarySlipId, x.EmployeeId, x.MonthYear }))
			?? throw new BusinessException(HRErrorCodes.SalaryPaymentExceptionConflict);
		await access.EnsureEmployeeWriteAllowedAsync(document.EmployeeId);
		var slip = await slips.FindAsync(x => x.TenantId == school && x.Id == document.SalarySlipId &&
			x.EmployeeId == document.EmployeeId && x.MonthYear == document.MonthYear);
		if (slip == null || slip.Status is not (SalarySlipStatus.Finalized or SalarySlipStatus.Paid) ||
			(await reader.ReadPendingCorrectionsAsync([slip.Id])).Count != 0)
			throw new BusinessException(HRErrorCodes.SalaryPaymentExceptionConflict);
		return slip;
	}

	private async Task SaveSettlementAsync(SalarySlip slip, SalaryPaymentException item, Guid key, string action)
	{
		await slips.UpdateAsync(slip);
		await audit.Value.WriteAsync(null, "salary_payment_exception", item.Id, slip.MonthYear, action,
			$"Salary payment exception {action}.", context: new
			{
				slip.Id, slip.PayrollExpenseId, item.DocumentId, item.Kind, item.Resolution
			}, correlationId: key.ToString("N"));
		await CurrentUnitOfWork!.SaveChangesAsync();
	}

	private SalaryPaymentExceptionDto Describe(SalaryPaymentException item, bool canResolve)
	{
		var school = CurrentTenant.Id!.Value;
		return new SalaryPaymentExceptionDto(item.Id, item.Kind, protection.Read(school, item.Id, "Reason", item.ProtectedReason),
			item.OpenedAt, canResolve, item.Resolution,
			item.ProtectedNote == null ? null : protection.Read(school, item.Id, "Note", item.ProtectedNote),
			item.DisplayReference(school, protection),
			item.ResolvedAt);
	}

	private async Task<bool> MayReconcileAsync() =>
		await AuthorizationService.IsGrantedAsync(Reconciliation.View) && await AuthorizationService.IsGrantedAsync(Reconciliation.Add);
}
