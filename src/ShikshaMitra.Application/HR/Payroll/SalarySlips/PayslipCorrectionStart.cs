using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Starts a draft from the latest applied correction, preserving the original issued evidence.</summary>
public class PayslipCorrectionStart(
	IRepository<PayslipCorrection, Guid> corrections,
	IRepository<PayslipDocument, Guid> documents,
	IRepository<WorkCalendarPolicy, Guid> calendars,
	IRepository<EmployeeAttendance, Guid> attendanceRecords,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots,
	ISalarySlipRepository slips,
	SalarySlipAccessService access,
	PayslipCommandReceipts commandReceipts,
	PayslipCorrectionEvidence evidence,
	Lazy<PayslipIssuanceService> issuance,
	IGuidGenerator ids) : ITransientDependency
{
	internal async Task<PayslipCorrectionDto> StartAsync(StartPayslipCorrectionDto input)
	{
		var document = await documents.GetAsync(input.DocumentId);
		await access.EnsureEmployeeWriteAllowedAsync(document.EmployeeId);
		var reason = input.Reason?.Trim() ?? throw new BusinessException(HRErrorCodes.PayslipConflict);
		var fingerprint = PayrollSubmissionEvidence.Fingerprint(new { document.Id, Reason = reason });
		var replay = await commandReceipts.ReplayAsync<PayslipCorrectionDto>(PayslipCommandReceipts.Start,
			input.IdempotencyKey, document, fingerprint);
		if (replay is not null)
		{
			await evidence.ReadDocumentBasisAsync(document, exactReplay: true);
			return replay;
		}
		var repeated = await corrections.FindAsync(x => x.SalarySlipId == document.SalarySlipId && x.RequestId == input.IdempotencyKey);
		if (repeated is not null && (repeated.SourceDocumentId != document.Id || repeated.Reason != reason ||
			document.CorrectionBasisVersion.HasValue || document.CorrectionBasisJson is not null ||
			repeated.CorrectionBasisVersion.HasValue || repeated.GetProperty<bool>(PayslipCommandReceipts.RequiredReceiptProperty)))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var basis = await evidence.ReadDocumentBasisAsync(document);
		var slip = await slips.GetAsync(document.SalarySlipId);
		slip.EnsureNoPaymentException();
		if (slip.Status is not (SalarySlipStatus.Finalized or SalarySlipStatus.Paid))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		if (repeated is not null) return PayslipCorrectionReader.ToDto(repeated);
		if ((await issuance.Value.GetCurrentAsync(document.SalarySlipId)).Id != document.Id ||
			await corrections.AnyAsync(x => x.SalarySlipId == document.SalarySlipId &&
				(x.Status == "DRAFT" || x.Status == "CALCULATED" || x.Status == "REVIEWED")))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var source = await snapshots.GetAsync(x => x.EmployeeId == document.EmployeeId && x.MonthYear == document.MonthYear);
		var academicYearId = basis?.AcademicYearId ?? (source.WorkCalendarPolicyId.HasValue
			? (await calendars.GetAsync(source.WorkCalendarPolicyId.Value)).AcademicYearId
			: throw new BusinessException(HRErrorCodes.PayslipConflict));
		var previousCorrection = (await corrections.GetListAsync(x => x.SalarySlipId == document.SalarySlipId &&
			x.Status == "APPLIED")).OrderByDescending(x => x.CompletedAt).FirstOrDefault();
		var correction = new PayslipCorrection(ids.Create(), document, academicYearId, reason, input.IdempotencyKey,
			Baseline(source, previousCorrection), basis?.RootSourceDocumentId);
		await InitializeAttendanceAsync(correction, basis, previousCorrection);
		// Continue from the last correction, so changing only attendance later cannot bring back an old amount.
		correction.InitializeAdjustments(JsonSerializer.Serialize(previousCorrection?.AdjustmentsJson is null
			? PayslipCorrectionLines.ReadOriginal(correction) : PayslipCorrectionLines.Read(previousCorrection)));
		correction.SetProperty(PayslipCommandReceipts.RequiredReceiptProperty, true);
		await corrections.InsertAsync(correction, autoSave: true);
		var result = PayslipCorrectionReader.ToDto(correction);
		await commandReceipts.RecordAsync(PayslipCommandReceipts.Start, input.IdempotencyKey, document, fingerprint, correction.Id, result);
		return result;
	}

	private static string Baseline(PayrollRunItemSnapshot source, PayslipCorrection? previousCorrection)
	{
		var baseline = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(source))!;
		if (previousCorrection?.SettlementMonth != null)
		{
			var prior = JsonSerializer.Deserialize<RunPayrollItem>(previousCorrection.CandidateJson!)!;
			baseline["NetPay"] = prior.NetPay;
			baseline["TotalDeduction"] = prior.TotalDeduction;
			baseline["EmployerCost"] = prior.EmployerCost;
			baseline["EarningComponentsJson"] = JsonSerializer.Serialize(prior.EarningComponents);
			baseline["DeductionComponentsJson"] = JsonSerializer.Serialize(prior.DeductionComponents);
			baseline["EmployerContributionsJson"] = JsonSerializer.Serialize(prior.EmployerContributions);
			baseline[nameof(source.StatutoryApplicationJson)] = prior.StatutoryApplicationJson;
			baseline[nameof(source.PayrollAdjustmentsJson)] = JsonSerializer.Serialize(prior.PayrollAdjustments);
		}
		return baseline.ToJsonString();
	}

	private async Task InitializeAttendanceAsync(PayslipCorrection correction, FrozenPayrollAttendanceBasis? basis,
		PayslipCorrection? previousCorrection)
	{
		if (basis is not null)
		{
			if (previousCorrection is not null && !PayslipCorrectionEvidence.SameBasis(
				PayslipCorrectionEvidence.ReadCorrectionBasis(previousCorrection), basis))
				throw new BusinessException(HRErrorCodes.PayslipConflict);
			var attendance = previousCorrection is not null
				? FrozenPayslipAttendanceReplay.Read(basis, previousCorrection.AttendanceJson) : FrozenPayslipAttendanceReplay.Initial(basis);
			correction.InitializeAttendance(JsonSerializer.Serialize(attendance));
		}
		else if (previousCorrection != null)
			correction.InitializeAttendance(previousCorrection.AttendanceJson);
		else
		{
			var date = DateOnly.ParseExact(correction.SourceMonth + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
			var attendance = await attendanceRecords.GetListAsync(x => x.EmployeeId == correction.EmployeeId &&
				x.AttendanceDate >= date && x.AttendanceDate < date.AddMonths(1));
			correction.InitializeAttendance(JsonSerializer.Serialize(attendance.OrderBy(x => x.AttendanceDate)
				.Select(x => new PayslipCorrectionAttendanceDto
				{
					Date = x.AttendanceDate,
					Status = x.StatusType,
					TimeIn = x.TimeIn,
					TimeOut = x.TimeOut
				})));
		}
	}
}
