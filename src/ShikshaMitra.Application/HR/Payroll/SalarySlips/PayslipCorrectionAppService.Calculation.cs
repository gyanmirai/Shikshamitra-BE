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
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public partial class PayslipCorrectionAppService
{
	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> StartAsync(StartPayslipCorrectionDto input)
	{
		await EnsureEditAsync();
		await fence.LockAsync();
		var document = await documents.GetAsync(input.DocumentId);
		await access.EnsureEmployeeWriteAllowedAsync(document.EmployeeId);
		var reason = input.Reason?.Trim() ?? throw new BusinessException(HRErrorCodes.PayslipConflict);
		var fingerprint = PayrollSubmissionEvidence.Fingerprint(new { document.Id, Reason = reason });
		var replay = await commandReceipts.ReplayAsync<PayslipCorrectionDto>(PayslipCommandReceipts.Start,
			input.IdempotencyKey, document, fingerprint);
		if (replay is not null)
		{
			await ReadDocumentBasisAsync(document, exactReplay: true);
			return replay;
		}
		var repeated = await corrections.FindAsync(x => x.SalarySlipId == document.SalarySlipId && x.RequestId == input.IdempotencyKey);
		if (repeated is not null && (repeated.SourceDocumentId != document.Id || repeated.Reason != reason ||
			document.CorrectionBasisVersion.HasValue || document.CorrectionBasisJson is not null ||
			repeated.CorrectionBasisVersion.HasValue || repeated.GetProperty<bool>(PayslipCommandReceipts.RequiredReceiptProperty)))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var basis = await ReadDocumentBasisAsync(document);
		var slip = await slips.GetAsync(document.SalarySlipId);
		slip.EnsureNoPaymentException();
		if (slip.Status is not (SalarySlipStatus.Finalized or SalarySlipStatus.Paid))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		if (repeated is not null) return ToDto(repeated);
		if ((await Issuance.GetCurrentAsync(document.SalarySlipId)).Id != document.Id ||
			await corrections.AnyAsync(x => x.SalarySlipId == document.SalarySlipId &&
				(x.Status == "DRAFT" || x.Status == "CALCULATED" || x.Status == "REVIEWED")))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var source = await snapshots.GetAsync(x => x.EmployeeId == document.EmployeeId && x.MonthYear == document.MonthYear);
		var academicYearId = basis?.AcademicYearId ?? (source.WorkCalendarPolicyId.HasValue
			? (await calendars.GetAsync(source.WorkCalendarPolicyId.Value)).AcademicYearId
			: throw new BusinessException(HRErrorCodes.PayslipConflict));
		var previousCorrection = (await corrections.GetListAsync(x => x.SalarySlipId == document.SalarySlipId &&
			x.Status == "APPLIED")).OrderByDescending(x => x.CompletedAt).FirstOrDefault();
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
		var correction = new PayslipCorrection(GuidGenerator.Create(), document, academicYearId,
			reason, input.IdempotencyKey, baseline.ToJsonString(), basis?.RootSourceDocumentId);
		var date = DateOnly.ParseExact(document.MonthYear + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
		if (basis is not null)
		{
			if (previousCorrection is not null && !SameBasis(ReadCorrectionBasis(previousCorrection), basis))
				throw new BusinessException(HRErrorCodes.PayslipConflict);
			var attendance = previousCorrection is not null
				? FrozenPayslipAttendanceReplay.Read(basis, previousCorrection.AttendanceJson) : FrozenPayslipAttendanceReplay.Initial(basis);
			correction.InitializeAttendance(JsonSerializer.Serialize(attendance));
		}
		else if (previousCorrection != null)
			correction.InitializeAttendance(previousCorrection.AttendanceJson);
		else
		{
			var attendance = await attendanceRecords.GetListAsync(x => x.EmployeeId == document.EmployeeId &&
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
		// Continue from the last correction, so changing only attendance later cannot bring back an old amount.
		correction.InitializeAdjustments(JsonSerializer.Serialize(previousCorrection?.AdjustmentsJson is null
			? PayslipCorrectionLines.ReadOriginal(correction) : PayslipCorrectionLines.Read(previousCorrection)));
		correction.SetProperty(PayslipCommandReceipts.RequiredReceiptProperty, true);
		await corrections.InsertAsync(correction, autoSave: true);
		var result = ToDto(correction);
		await commandReceipts.RecordAsync(PayslipCommandReceipts.Start, input.IdempotencyKey, document, fingerprint, correction.Id, result);
		return result;
	}
	[UnitOfWork(true)]
	public virtual async Task<PayslipCorrectionDto> CalculateAsync(Guid id, CalculatePayslipCorrectionDto input)
	{
		await EnsureEditAsync();
		await fence.LockAsync();
		var correction = await LoadForChangeAsync(id, input.ConcurrencyStamp);
		var revision = await fence.LockMonthAsync(correction.SourceMonth);
		var (lines, withholding) = await ReadProposedLinesAsync(correction, input.Adjustments);
		if (correction.CorrectionBasisVersion.HasValue)
		{
			if (input.AttendanceEdits is null || input.Attendance is { Count: > 0 })
				throw new BusinessException(HRErrorCodes.PayslipConflict);
			var basis = ReadCorrectionBasis(correction);
			var current = FrozenPayslipAttendanceReplay.Read(basis, correction.AttendanceJson);
			var edited = FrozenPayslipAttendanceReplay.Edit(basis, current, input.AttendanceEdits);
			var computed = await CalculateFrozenAsync(correction, basis, edited, lines, withholding);
			correction.Calculate(JsonSerializer.Serialize(edited), PayslipCorrectionLines.Save(lines, computed), JsonSerializer.Serialize(computed), revision, CurrentUser.Id ?? Guid.Empty);
			await corrections.UpdateAsync(correction, autoSave: true);
			return await WithApprovalAsync(correction);
		}
		if (input.AttendanceEdits is not null) throw new BusinessException(HRErrorCodes.PayslipConflict);
		if (input.Attendance == null || input.Attendance.Count > 31 || input.Attendance.Any(x => x == null))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var attendance = input.Attendance.Select(x => new EmployeeAttendance
		{
			EmployeeId = correction.EmployeeId,
			TenantId = correction.TenantId,
			AttendanceDate = x.Date,
			StatusType = x.Status,
			TimeIn = x.TimeIn,
			TimeOut = x.TimeOut
		}).ToList();
		var candidate = await Calculator.CalculateCorrectionAsync(correction.EmployeeId, correction.SourceMonth,
			correction.AcademicYearId, attendance, PayslipCorrectionLines.ToAdjustments(lines, correction),
			withholding: withholding, originalSnapshotJson: correction.OriginalSnapshotJson);
		correction.Calculate(JsonSerializer.Serialize(input.Attendance), PayslipCorrectionLines.Save(lines, candidate), JsonSerializer.Serialize(candidate), revision, CurrentUser.Id ?? Guid.Empty);
		await corrections.UpdateAsync(correction, autoSave: true);
		return await WithApprovalAsync(correction);
	}

	private async Task<RunPayrollItem> RecalculateAsync(PayslipCorrection correction)
	{
		var lines = PayslipCorrectionLines.Read(correction);
		var withholding = await ValidateLinesAsync(correction, lines);
		if (correction.CorrectionBasisVersion.HasValue)
		{
			var basis = ReadCorrectionBasis(correction);
			return await CalculateFrozenAsync(correction, basis,
				FrozenPayslipAttendanceReplay.Read(basis, correction.AttendanceJson), lines, withholding);
		}
		var attendance = JsonSerializer.Deserialize<List<PayslipCorrectionAttendanceDto>>(correction.AttendanceJson)!;
		return await Calculator.CalculateCorrectionAsync(correction.EmployeeId, correction.SourceMonth,
			correction.AcademicYearId, attendance.Select(x => new EmployeeAttendance
			{
				EmployeeId = correction.EmployeeId,
				TenantId = correction.TenantId,
				AttendanceDate = x.Date,
				StatusType = x.Status,
				TimeIn = x.TimeIn,
				TimeOut = x.TimeOut
			}).ToList(), PayslipCorrectionLines.ToAdjustments(lines, correction), withholding: withholding, originalSnapshotJson: correction.OriginalSnapshotJson);
	}

	private Task<RunPayrollItem> CalculateFrozenAsync(PayslipCorrection correction, FrozenPayrollAttendanceBasis basis,
		FrozenAttendanceCandidate attendance, List<PayslipCorrectionLine> lines, CorrectionWithholdingBasis? withholding)
	{
		var rows = basis.Days.Zip(attendance.Days).Zip(attendance.Results)
			.Where(item => item.First.First.EmploymentEligible && item.First.Second.RecordPresent)
			.Select(item => FrozenPayslipAttendanceReplay.AsAttendance(basis, item.First.First, item.First.Second, item.Second.Classified))
			.ToList();
		using var original = JsonDocument.Parse(correction.OriginalSnapshotJson);
		var holidayImpact = original.RootElement.TryGetProperty("HolidayImpactJson", out var holiday) &&
			holiday.ValueKind == JsonValueKind.String ? holiday.GetString() : null;
		return Calculator.CalculateCorrectionAsync(correction.EmployeeId, correction.SourceMonth, correction.AcademicYearId,
			rows, PayslipCorrectionLines.ToAdjustments(lines, correction), new FrozenCorrectionCalculation(basis, attendance, holidayImpact),
			withholding, correction.OriginalSnapshotJson);
	}
	internal static void EnsureSameCalculation(RunPayrollItem expected, RunPayrollItem actual)
	{
		// jsonb also normalizes negative zero and decimal scale; compare exact values without rounding.
		if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(expected), JsonSerializer.SerializeToElement(actual)))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
	}
}
