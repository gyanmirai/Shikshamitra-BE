using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

[RemoteService(false)]
public partial class PayslipCorrectionAppService(IRepository<PayslipCorrection, Guid> corrections,
	IRepository<PayslipDocument, Guid> documents, IRepository<WorkCalendarPolicy, Guid> calendars,
	IRepository<EmployeeAttendance, Guid> attendanceRecords,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots, ISalarySlipRepository slips,
	SalarySlipAccessService access, IPayrollInputRevisionStore fence, PayslipIssuanceService issuance,
	PayrollSnapshotRefresher calculator, SalarySlipSnapshotWriter writer,
	EsiContinuityInvalidator continuity, IRepository<PayrollPreviewRun, Guid> previewRuns,
	IRepository<PayrollPreviewEmployee, Guid> previewEmployees, IRepository<PayrollRunReview, Guid> payrollReviews,
	PayrollScopedEmployeeResolver employeeScope) : ApplicationService, IPayslipCorrectionAppService
{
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
	public async Task<List<PayslipCorrectionDto>> GetAsync(Guid documentId)
	{
		await EnsureReadAsync();
		var document = await documents.GetAsync(documentId);
		await access.EnsureEmployeeScopeAllowedAsync(document.EmployeeId);
		return (await corrections.GetListAsync(x => x.SalarySlipId == document.SalarySlipId))
			.OrderByDescending(x => x.CreationTime).Select(ToDto).ToList();
	}
	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> ReviewAsync(Guid id, PayslipCorrectionActionDto input)
	{
		await EnsureEditAsync();
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Add);
		var revision = await fence.LockAsync();
		var correction = await LoadForChangeAsync(id, input.ConcurrencyStamp);
		var candidate = JsonSerializer.Deserialize<RunPayrollItem>(correction.CandidateJson ?? "null")
			?? throw new BusinessException(HRErrorCodes.PayslipConflict);
		// Coverage evidence can change without bumping the ordinary input revision.
		// Re-run under the tenant fence before accepting a review of saved evidence.
		EnsureSameCalculation(candidate, await RecalculateAsync(correction));
		var snapshot = new PayrollRunItemSnapshot(GuidGenerator.Create(), correction.TenantId,
			correction.SourceMonth, correction.EmployeeId);
		PayrollRunProjection.ApplySnapshotValues(snapshot, candidate, JsonSerializer.Serialize(candidate.IssueCodes),
			JsonSerializer.Serialize(candidate.AttendancePolicyWarnings), JsonSerializer.Serialize(candidate.EarningComponents),
			JsonSerializer.Serialize(candidate.DeductionComponents), JsonSerializer.Serialize(candidate.EmployerContributions),
			JsonSerializer.Serialize(candidate.PayrollAdjustments));
		PayrollLockPreconditionGuard.EnsureNoBlockingSetupIssues([correction.EmployeeId],
			new Dictionary<Guid, PayrollRunItemSnapshot> { [correction.EmployeeId] = snapshot }, correction.SourceMonth);
		correction.Review(revision, CurrentUser.Id ?? Guid.Empty, Clock.Now);
		await corrections.UpdateAsync(correction, autoSave: true);
		return ToDto(correction);
	}
	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> CancelAsync(Guid id, PayslipCorrectionActionDto input)
	{
		await EnsureEditAsync();
		await fence.LockAsync();
		var existing = await corrections.GetAsync(id);
		await access.EnsureEmployeeScopeAllowedAsync(existing.EmployeeId);
		if (existing.Status == "CANCELLED") return ToDto(existing);
		var correction = await LoadForChangeAsync(id, input.ConcurrencyStamp);
		correction.Cancel(CurrentUser.Id ?? Guid.Empty, Clock.Now);
		await corrections.UpdateAsync(correction, autoSave: true);
		return ToDto(correction);
	}
	private async Task<PayslipCorrection> LoadForChangeAsync(Guid id, string stamp)
	{
		var correction = await corrections.GetAsync(id);
		await access.EnsureEmployeeScopeAllowedAsync(correction.EmployeeId);
		if (string.IsNullOrWhiteSpace(stamp) || correction.ConcurrencyStamp != stamp || !correction.IsActive ||
			(await issuance.GetCurrentAsync(correction.SalarySlipId)).Id != correction.SourceDocumentId)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var slip = await slips.GetAsync(correction.SalarySlipId);
		if (slip.Status is not (SalarySlipStatus.Finalized or SalarySlipStatus.Paid))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		return correction;
	}

	private static PayslipCorrectionDto ToDto(PayslipCorrection value)
	{
		using var original = JsonDocument.Parse(value.OriginalSnapshotJson);
		var facts = original.RootElement;
		return new(value.Id, value.SourceDocumentId, value.Reason, value.Status, value.ConcurrencyStamp,
			value.CandidateJson == null ? null : JsonSerializer.Deserialize<RunPayrollItem>(value.CandidateJson),
			value.ReviewedBy, value.ReviewedAt, value.ResultDocumentId, value.SettlementMonth)
		{
			SourceMonth = value.SourceMonth,
			Attendance = JsonSerializer.Deserialize<List<PayslipCorrectionAttendanceDto>>(value.AttendanceJson)!,
			OriginalNetPay = facts.GetProperty("NetPay").GetDecimal(),
			OriginalDeductions = facts.GetProperty("TotalDeduction").GetDecimal(),
			OriginalEarnings = facts.GetProperty("NetPay").GetDecimal() + facts.GetProperty("TotalDeduction").GetDecimal(),
			OriginalEmployerCost = facts.GetProperty("EmployerCost").GetDecimal()
		};
	}
}
