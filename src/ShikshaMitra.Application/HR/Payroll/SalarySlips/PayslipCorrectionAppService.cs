using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

[RemoteService(false)]
public class PayslipCorrectionAppService(
	PayslipCorrectionReader reader,
	PayslipCorrectionApproval approval,
	IPayrollInputRevisionStore fence,
	IRepository<PayslipCorrection, Guid> corrections,
	Lazy<PayslipCorrectionStart> start,
	Lazy<PayslipCorrectionSourceReader> source,
	Lazy<PayslipCorrectionCalculator> calculator,
	Lazy<PayslipCorrectionCompletion> completion,
	Lazy<HrNotificationCapture> notifications) : ApplicationService, IPayslipCorrectionAppService
{
	public async Task<List<PayslipCorrectionDto>> GetAsync(Guid documentId)
	{
		await EnsureReadAsync();
		return await reader.GetAsync(documentId);
	}

	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> StartAsync(StartPayslipCorrectionDto input)
	{
		await EnsureEditAsync();
		await fence.LockAsync();
		return await start.Value.StartAsync(input);
	}

	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> CalculateAsync(Guid id, CalculatePayslipCorrectionDto input)
	{
		await EnsureEditAsync();
		await fence.LockAsync();
		var correction = await source.Value.ForWriteAsync(id);
		var slip = await source.Value.ForChangeAsync(correction, input.ConcurrencyStamp);
		var revision = await fence.LockMonthAsync(correction.SourceMonth);
		await calculator.Value.CalculateAsync(correction, slip, input, revision);
		await corrections.UpdateAsync(correction, autoSave: true);
		return await reader.WithApprovalAsync(correction);
	}

	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> ReviewAsync(Guid id, PayslipCorrectionActionDto input)
	{
		await EnsureEditAsync();
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Add);
		await fence.LockAsync();
		var correction = await source.Value.ForWriteAsync(id);
		var slip = await source.Value.ForChangeAsync(correction, input.ConcurrencyStamp);
		var revision = await fence.LockMonthAsync(correction.SourceMonth);
		await calculator.Value.VerifyForReviewAsync(correction, slip);
		correction.Review(revision, CurrentUser.Id ?? Guid.Empty, Clock.Now);
		await corrections.UpdateAsync(correction, autoSave: true);
		await notifications.Value.PayslipCorrectionReviewedAsync(correction);
		return await reader.WithApprovalAsync(correction);
	}

	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> CancelAsync(Guid id, PayslipCorrectionActionDto input)
	{
		await EnsureEditAsync();
		await fence.LockAsync();
		var correction = await source.Value.ForWriteAsync(id);
		if (correction.Status == "CANCELLED") return PayslipCorrectionReader.ToDto(correction);
		await source.Value.ForChangeAsync(correction, input.ConcurrencyStamp);
		correction.Cancel(CurrentUser.Id ?? Guid.Empty, Clock.Now);
		await corrections.UpdateAsync(correction, autoSave: true);
		return PayslipCorrectionReader.ToDto(correction);
	}

	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> ApplyAsync(Guid id, PayslipCorrectionActionDto input)
	{
		await EnsureCompleteAsync();
		await fence.LockAsync();
		return await completion.Value.CompleteAsync(id, input.ConcurrencyStamp, CurrentUser.Id ?? Guid.Empty, null);
	}

	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> SettleAsync(Guid id, SettlePayslipCorrectionDto input)
	{
		await EnsureCompleteAsync();
		await fence.LockAsync();
		return await completion.Value.CompleteAsync(id, input.ConcurrencyStamp, CurrentUser.Id ?? Guid.Empty, input);
	}

	private async Task EnsureReadAsync()
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View);
	}

	private async Task EnsureEditAsync()
	{
		await EnsureReadAsync();
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.Add);
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments);
	}

	private async Task EnsureCompleteAsync()
	{
		await EnsureReadAsync();
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Lock);
		// Only an approval workflow lets someone complete a correction without permission to prepare one.
		if (!await approval.IsRequiredAsync()) await EnsureEditAsync();
	}
}
