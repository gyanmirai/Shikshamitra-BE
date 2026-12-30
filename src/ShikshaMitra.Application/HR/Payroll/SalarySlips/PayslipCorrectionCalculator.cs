using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.Timing;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Uses the same line, withholding and attendance rules for the draft and all later rechecks.</summary>
public class PayslipCorrectionCalculator(
	PayrollSnapshotRefresher payroll,
	PayrollAdjustmentReader adjustmentRules,
	SalaryTdsRuleReader tdsRules,
	IGuidGenerator ids,
	ICurrentUser user,
	IClock clock) : ITransientDependency
{
	internal async Task CalculateAsync(PayslipCorrection correction, SalarySlip slip,
		CalculatePayslipCorrectionDto input, Guid revision)
	{
		var lines = await ProposedLinesAsync(correction, input.Adjustments);
		var (attendance, candidate) = await ComputeAsync(correction, slip, lines, input);
		correction.Calculate(attendance, PayslipCorrectionLines.Save(lines, candidate),
			JsonSerializer.Serialize(candidate), revision, user.Id ?? Guid.Empty);
	}

	internal async Task VerifyForReviewAsync(PayslipCorrection correction, SalarySlip slip)
	{
		var (candidate, _) = await VerifyAsync(correction, slip);
		var snapshot = new PayrollRunItemSnapshot(ids.Create(), correction.TenantId,
			correction.SourceMonth, correction.EmployeeId);
		PopulateCheckedSnapshot(correction, snapshot, candidate);
	}

	internal async Task<(RunPayrollItem Saved, RunPayrollItem Recalculated)> VerifyAsync(
		PayslipCorrection correction, SalarySlip slip)
	{
		var saved = JsonSerializer.Deserialize<RunPayrollItem>(correction.CandidateJson ?? "null")
			?? throw new BusinessException(HRErrorCodes.PayslipConflict);
		var (_, recalculated) = await ComputeAsync(correction, slip, PayslipCorrectionLines.Read(correction), null);
		EnsureSameCalculation(saved, recalculated);
		return (saved, recalculated);
	}

	internal static void PopulateCheckedSnapshot(PayslipCorrection correction, PayrollRunItemSnapshot snapshot, RunPayrollItem candidate)
	{
		PayrollRunProjection.ApplySnapshotValues(snapshot, candidate, JsonSerializer.Serialize(candidate.IssueCodes),
			JsonSerializer.Serialize(candidate.AttendancePolicyWarnings), JsonSerializer.Serialize(candidate.EarningComponents),
			JsonSerializer.Serialize(candidate.DeductionComponents), JsonSerializer.Serialize(candidate.EmployerContributions),
			JsonSerializer.Serialize(candidate.PayrollAdjustments));
		PayrollLockPreconditionGuard.EnsureNoBlockingSetupIssues([correction.EmployeeId],
			new Dictionary<Guid, PayrollRunItemSnapshot> { [correction.EmployeeId] = snapshot }, correction.SourceMonth);
	}

	private async Task<List<PayslipCorrectionLine>> ProposedLinesAsync(PayslipCorrection correction,
		List<PayslipCorrectionLineDto>? edits)
	{
		var current = PayslipCorrectionLines.Read(correction);
		if (edits == null) return current;
		var (year, month, _) = PayrollRunRules.ParseMonth(correction.SourceMonth);
		var policy = edits.Any(x => x?.SalaryTds != null) ? await tdsRules.ReadAsync(year, month) : null;
		var proposed = PayslipCorrectionLines.Edit(current, edits, correction.SourceMonth, clock.Now, user.Id, ids.Create, policy);
		// An issued line can keep a component the school has since retired.
		var components = current.Select(x => x.EarningComponentId).ToHashSet();
		foreach (var line in proposed.Where(x => !components.Contains(x.EarningComponentId)))
			await adjustmentRules.ValidateEarningComponentAsync(line.EarningComponentId, line.IsEarning);
		// Calculate from the saved form, so review and completion compare the same values.
		return JsonSerializer.Deserialize<List<PayslipCorrectionLine>>(JsonSerializer.Serialize(proposed))!;
	}

	private static CorrectionWithholdingBasis? Withholding(PayslipCorrection correction, SalarySlip source,
		List<PayslipCorrectionLine> proposed)
	{
		if (source.Status == SalarySlipStatus.Paid)
		{
			PayslipCorrectionLines.EnsureAllowedAfterPayment(PayslipCorrectionLines.ReadOriginal(correction), proposed);
			// The paid slip stays unchanged. The target month's payroll checks its settlement earnings.
			return null;
		}
		return new CorrectionWithholdingBasis(source.TotalEarning,
			source.Deductions.Any(line => line.Amount > 0m &&
				ReviewedSalaryTds.WasWithheld(line.SemanticType, line.ClassificationVersion, line.Name)));
	}

	private async Task<(string Attendance, RunPayrollItem Candidate)> ComputeAsync(PayslipCorrection correction,
		SalarySlip slip, List<PayslipCorrectionLine> lines, CalculatePayslipCorrectionDto? input)
	{
		var withholding = Withholding(correction, slip, lines);
		var (json, rows, frozen) = correction.CorrectionBasisVersion.HasValue
			? FrozenAttendance(correction, input)
			: LegacyAttendance(correction, input);
		var candidate = await payroll.CalculateCorrectionAsync(correction.EmployeeId, correction.SourceMonth,
			correction.AcademicYearId, rows, PayslipCorrectionLines.ToAdjustments(lines, correction),
			frozen, withholding, correction.OriginalSnapshotJson);
		return (json, candidate);
	}

	private static (string Json, List<EmployeeAttendance> Rows, FrozenCorrectionCalculation? Frozen) LegacyAttendance(
		PayslipCorrection correction, CalculatePayslipCorrectionDto? input)
	{
		if (input?.AttendanceEdits is not null) throw new BusinessException(HRErrorCodes.PayslipConflict);
		var days = input is null
			? JsonSerializer.Deserialize<List<PayslipCorrectionAttendanceDto>>(correction.AttendanceJson)
			: input.Attendance;
		if (days == null || days.Count > 31 || days.Any(x => x == null))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var attendance = days.Select(x => new EmployeeAttendance
		{
			EmployeeId = correction.EmployeeId,
			TenantId = correction.TenantId,
			AttendanceDate = x.Date,
			StatusType = x.Status,
			TimeIn = x.TimeIn,
			TimeOut = x.TimeOut
		}).ToList();
		return (input is null ? correction.AttendanceJson : JsonSerializer.Serialize(days), attendance, null);
	}

	private static (string Json, List<EmployeeAttendance> Rows, FrozenCorrectionCalculation? Frozen) FrozenAttendance(
		PayslipCorrection correction, CalculatePayslipCorrectionDto? input)
	{
		if (input is not null && (input.AttendanceEdits is null || input.Attendance is { Count: > 0 }))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var basis = PayslipCorrectionEvidence.ReadCorrectionBasis(correction);
		var attendance = FrozenPayslipAttendanceReplay.Read(basis, correction.AttendanceJson);
		if (input is not null)
			attendance = FrozenPayslipAttendanceReplay.Edit(basis, attendance, input.AttendanceEdits!);
		var rows = basis.Days.Zip(attendance.Days).Zip(attendance.Results)
			.Where(item => item.First.First.EmploymentEligible && item.First.Second.RecordPresent)
			.Select(item => FrozenPayslipAttendanceReplay.AsAttendance(basis, item.First.First, item.First.Second, item.Second.Classified))
			.ToList();
		using var original = JsonDocument.Parse(correction.OriginalSnapshotJson);
		var holidayImpact = original.RootElement.TryGetProperty("HolidayImpactJson", out var holiday) &&
			holiday.ValueKind == JsonValueKind.String ? holiday.GetString() : null;
		return (input is null ? correction.AttendanceJson : JsonSerializer.Serialize(attendance), rows,
			new FrozenCorrectionCalculation(basis, attendance, holidayImpact));
	}

	internal static void EnsureSameCalculation(RunPayrollItem expected, RunPayrollItem actual)
	{
		// jsonb also normalizes negative zero and decimal scale; compare exact values without rounding.
		if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(expected), JsonSerializer.SerializeToElement(actual)))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
	}
}
