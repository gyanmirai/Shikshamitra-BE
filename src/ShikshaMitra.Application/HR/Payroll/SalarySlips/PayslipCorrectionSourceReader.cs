using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Checks employee independence, source lineage and the active document under the payroll lock.</summary>
public class PayslipCorrectionSourceReader(
	IRepository<PayslipCorrection, Guid> corrections,
	IRepository<PayslipDocument, Guid> documents,
	ISalarySlipRepository slips,
	SalarySlipAccessService access,
	PayslipCorrectionEvidence evidence,
	IPayrollInputRevisionStore fence,
	Lazy<PayslipIssuanceService> issuance) : ITransientDependency
{
	internal async Task<PayslipCorrection> ForWriteAsync(Guid id)
	{
		var correction = await corrections.GetAsync(id);
		await access.EnsureEmployeeWriteAllowedAsync(correction.EmployeeId);
		return correction;
	}

	internal async Task<SalarySlip> ForChangeAsync(PayslipCorrection correction, string stamp)
	{
		var source = await documents.GetAsync(correction.SourceDocumentId);
		var basis = await evidence.ReadDocumentBasisAsync(source);
		PayslipCorrectionEvidence.EnsureCorrectionSource(correction, source, basis);
		return await CurrentSlipAsync(correction, stamp);
	}

	internal async Task<(PayslipCorrection Correction, PayslipDocument Source, Guid Revision)> ForCompletionAsync(Guid id)
	{
		var correction = await corrections.GetAsync(id);
		var revision = await fence.LockMonthAsync(correction.SourceMonth);
		await access.EnsureEmployeeWriteAllowedAsync(correction.EmployeeId);
		var source = await documents.GetAsync(correction.SourceDocumentId);
		return (correction, source, revision);
	}

	internal async Task<FrozenPayrollAttendanceBasis?> ValidateReplaySourceAsync(PayslipCorrection correction,
		PayslipDocument source, bool exactReplay)
	{
		if (!exactReplay && correction.Status == "APPLIED" &&
			(correction.CorrectionBasisVersion.HasValue || source.CorrectionBasisVersion.HasValue))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var basis = await evidence.ReadDocumentBasisAsync(source, exactReplay);
		PayslipCorrectionEvidence.EnsureCorrectionSource(correction, source, basis);
		return basis;
	}

	// Replay is intentionally resolved before checking for a newer issued revision.
	private async Task<SalarySlip> CurrentSlipAsync(PayslipCorrection correction, string stamp)
	{
		if (string.IsNullOrWhiteSpace(stamp) || correction.ConcurrencyStamp != stamp || !correction.IsActive ||
			(await issuance.Value.GetCurrentAsync(correction.SalarySlipId)).Id != correction.SourceDocumentId)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var slip = await slips.GetAsync(correction.SalarySlipId);
		if (slip.Status is not (SalarySlipStatus.Finalized or SalarySlipStatus.Paid))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		return slip;
	}
}
