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
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

[RemoteService(false)]
public partial class PayslipCorrectionAppService(IRepository<PayslipCorrection, Guid> corrections,
	IRepository<PayslipDocument, Guid> documents, IRepository<WorkCalendarPolicy, Guid> calendars,
	IRepository<EmployeeAttendance, Guid> attendanceRecords,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots, ISalarySlipRepository slips,
	SalarySlipAccessService access, IPayrollInputRevisionStore fence, PayslipIssuanceService issuance,
	PayslipCommandReceipts commandReceipts,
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
		var document = await FindDocumentBasisAsync(documentId)
			?? throw new EntityNotFoundException(typeof(PayslipDocument), documentId);
		await access.EnsureEmployeeScopeAllowedAsync(document.EmployeeId);
		await ReadIssuedBasisAsync(document);
		return (await corrections.GetListAsync(x => x.SalarySlipId == document.SalarySlipId))
			.OrderByDescending(x => x.CreationTime).Select(ToDto).ToList();
	}
	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> ReviewAsync(Guid id, PayslipCorrectionActionDto input)
	{
		await EnsureEditAsync();
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Add);
		await fence.LockAsync();
		var correction = await LoadForChangeAsync(id, input.ConcurrencyStamp);
		var revision = await fence.LockMonthAsync(correction.SourceMonth);
		var candidate = JsonSerializer.Deserialize<RunPayrollItem>(correction.CandidateJson ?? "null")
			?? throw new BusinessException(HRErrorCodes.PayslipConflict);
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
		var source = await documents.GetAsync(correction.SourceDocumentId);
		var basis = await ReadDocumentBasisAsync(source);
		EnsureCorrectionSource(correction, source, basis);
		if (string.IsNullOrWhiteSpace(stamp) || correction.ConcurrencyStamp != stamp || !correction.IsActive ||
			(await issuance.GetCurrentAsync(correction.SalarySlipId)).Id != correction.SourceDocumentId)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var slip = await slips.GetAsync(correction.SalarySlipId);
		if (slip.Status is not (SalarySlipStatus.Finalized or SalarySlipStatus.Paid))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		return correction;
	}

	private static void EnsureCorrectionSource(PayslipCorrection correction, PayslipDocument source, FrozenPayrollAttendanceBasis? basis)
	{
		if (source.Id != correction.SourceDocumentId || source.TenantId != correction.TenantId)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		if (source.EmployeeId != correction.EmployeeId || source.SalarySlipId != correction.SalarySlipId ||
			source.MonthYear != correction.SourceMonth || source.CorrectionBasisVersion != correction.CorrectionBasisVersion ||
			basis is not null && !SameBasis(basis, ReadCorrectionBasis(correction)))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
	}

	private async Task<FrozenPayrollAttendanceBasis?> ReadDocumentBasisAsync(PayslipDocument document, bool exactReplay = false)
	{
		try { return await ReadIssuedBasisAsync(PayslipDocumentBasisEvidence.FromDocument(document)); }
		catch (BusinessException) when (exactReplay) { throw new BusinessException(HRErrorCodes.PayslipConflict); }
	}

	private async Task<PayslipDocumentBasisEvidence?> FindDocumentBasisAsync(Guid documentId)
	{
		var query = await documents.GetQueryableAsync();
		return await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.Id == documentId)
			.Select(x => new PayslipDocumentBasisEvidence(x.Id, x.TenantId, x.SalarySlipId, x.EmployeeId,
				x.MonthYear, x.Revision, x.CorrectionBasisVersion, x.CorrectionBasisJson)));
	}

	private async Task<FrozenPayrollAttendanceBasis?> ReadIssuedBasisAsync(PayslipDocumentBasisEvidence document)
	{
		var basis = PayslipIssuanceService.ValidateDocumentBasis(document);
		if (basis?.RootSourceDocumentId is Guid rootId && document.Id != rootId)
		{
			var root = await FindDocumentBasisAsync(rootId);
			if (root is null || root.Revision != 1 || root.SalarySlipId != document.SalarySlipId ||
				PayslipIssuanceService.ValidateDocumentBasis(root) is not { } original || !SameBasis(basis, original))
				throw new BusinessException(HRErrorCodes.PayslipDocumentInvalid);
		}
		return basis;
	}

	private static FrozenPayrollAttendanceBasis ReadCorrectionBasis(PayslipCorrection correction)
	{
		var basis = FrozenPayrollAttendanceBasis.Read(correction.CorrectionBasisVersion, correction.OriginalAttendanceEvidenceJson);
		if (basis is null || basis.RootSourceDocumentId != correction.RootSourceDocumentId ||
			basis.EmployeeId != correction.EmployeeId || basis.TenantId != correction.TenantId || basis.Month != correction.SourceMonth ||
			basis.AcademicYearId != correction.AcademicYearId)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		return basis;
	}

	private static bool SameBasis(FrozenPayrollAttendanceBasis left, FrozenPayrollAttendanceBasis right) =>
		JsonElement.DeepEquals(JsonSerializer.SerializeToElement(left), JsonSerializer.SerializeToElement(right));

	private static PayslipCorrectionDto ToDto(PayslipCorrection value)
	{
		using var original = JsonDocument.Parse(value.OriginalSnapshotJson);
		var facts = original.RootElement;
		return new(value.Id, value.SourceDocumentId, value.Reason, value.Status, value.ConcurrencyStamp,
			value.CandidateJson == null ? null : JsonSerializer.Deserialize<RunPayrollItem>(value.CandidateJson),
			value.ReviewedBy, value.ReviewedAt, value.ResultDocumentId, value.SettlementMonth)
		{
			SourceMonth = value.SourceMonth,
			AttendanceEvidenceVersion = value.CorrectionBasisVersion,
			Attendance = ReadAttendance(value),
			OriginalNetPay = facts.GetProperty("NetPay").GetDecimal(),
			OriginalDeductions = facts.GetProperty("TotalDeduction").GetDecimal(),
			OriginalEarnings = facts.GetProperty("NetPay").GetDecimal() + facts.GetProperty("TotalDeduction").GetDecimal(),
			OriginalEmployerCost = facts.GetProperty("EmployerCost").GetDecimal()
		};
	}

	private static List<PayslipCorrectionAttendanceDto> ReadAttendance(PayslipCorrection value)
	{
		if (!value.CorrectionBasisVersion.HasValue)
			return JsonSerializer.Deserialize<List<PayslipCorrectionAttendanceDto>>(value.AttendanceJson)!;
		var basis = ReadCorrectionBasis(value);
		var candidate = FrozenPayslipAttendanceReplay.Read(basis, value.AttendanceJson);
		return basis.Days.Zip(candidate.Days).Zip(candidate.Results).Select(item => new PayslipCorrectionAttendanceDto
		{
			Date = item.First.First.Date,
			RecordPresent = item.First.Second.RecordPresent,
			Status = item.Second.Classified ?? EmployeeAttendanceStatusType.FullDayLeave,
			TimeIn = item.First.Second.In.LegacyValue,
			TimeOut = item.First.Second.Out.LegacyValue,
			SchoolLocalTimeIn = FrozenPayslipAttendanceReplay.Clock(item.First.Second.In.SchoolClock),
			SchoolLocalTimeOut = FrozenPayslipAttendanceReplay.Clock(item.First.Second.Out.SchoolClock),
			RequiresExplicitPunchEdit = item.First.First.Mode.HasValue && item.First.First.Mode != FrozenAttendanceMode.ApprovedHalfNoAttendance,
			AttendanceReadOnly = !item.First.First.EmploymentEligible || item.First.First.UnresolvedHalfDayContext ||
				item.First.First.Mode == FrozenAttendanceMode.ApprovedHalfNoAttendance,
			HasApprovedHalfDay = item.First.First.ApprovedLeaveId.HasValue,
			ApprovedPaidUnits = item.First.First.ApprovedLeaveId.HasValue ? item.First.First.LeaveUnits?.PaidUnits : null,
			ApprovedUnpaidUnits = item.First.First.ApprovedLeaveId.HasValue ? item.First.First.LeaveUnits?.UnpaidUnits : null,
			CanEditPunches = item.First.First.Mode != FrozenAttendanceMode.ApprovedHalfStatusOnly &&
				item.First.First.Mode != FrozenAttendanceMode.ApprovedHalfNoAttendance,
			CanReplacePunches = item.First.First.SchoolTimeZoneId != null,
			CanRestoreOriginalPunches = value.IsActive && item.First.First.EmploymentEligible && FrozenPayslipAttendanceReplay.CanRestore(item.First.First)
		}).ToList();
	}
}
