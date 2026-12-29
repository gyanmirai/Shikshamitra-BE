using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>A one-off payroll line proposed by a correction. The original payroll adjustment is never edited.</summary>
internal sealed record PayslipCorrectionLine(Guid Id, string Name, decimal Amount, bool IsEarning, string Reason)
{
	public Guid? EarningComponentId { get; init; }
	public string? Description { get; init; }
	public string? SourceType { get; init; }
	public Guid? SourceId { get; init; }
	public bool IsSystemGenerated { get; init; }
	public DateTime? CreationTime { get; init; }
	public Guid? CreatorId { get; init; }
	/// <summary>Annual TDS inputs. Never copy this to the payslip, exports or responses.</summary>
	public string? SalaryTdsEvidence { get; init; }

	internal bool IsIncomeTax => !IsEarning && ReviewedSalaryTds.IsWithholding(SourceType);
}

internal static class PayslipCorrectionLines
{
	internal const int MaximumLines = 50;

	/// <summary>Lines proposed by this correction. Corrections started before amounts were editable use the issued lines.</summary>
	internal static List<PayslipCorrectionLine> Read(PayslipCorrection correction) =>
		correction.AdjustmentsJson is null ? ReadOriginal(correction)
			: JsonSerializer.Deserialize<List<PayslipCorrectionLine>>(correction.AdjustmentsJson)
				?? throw new BusinessException(HRErrorCodes.PayslipConflict);

	internal static List<PayslipCorrectionLine> ReadOriginal(PayslipCorrection correction)
	{
		using var original = JsonDocument.Parse(correction.OriginalSnapshotJson);
		return original.RootElement.TryGetProperty(nameof(PayrollRunItemSnapshot.PayrollAdjustmentsJson), out var lines)
			? FromIssued(lines.GetString()) : [];
	}

	internal static List<PayslipCorrectionLine> FromIssued(string? adjustmentsJson) =>
		FromDtos(JsonSerializer.Deserialize<List<PayrollAdjustmentDto>>(adjustmentsJson ?? "[]") ?? []);

	private static List<PayslipCorrectionLine> FromDtos(IEnumerable<PayrollAdjustmentDto> adjustments) =>
		adjustments.Select(x => new PayslipCorrectionLine(x.Id, x.Name, x.Amount, x.IsEarning, x.Reason)
			{
				EarningComponentId = x.EarningComponentId,
				Description = x.Description,
				SourceType = x.SourceType ?? (!x.IsSystemGenerated && !x.IsEarning && ReviewedSalaryTds.WasWithheld(null, null, x.Name)
					? ReviewedSalaryTds.ManualSourceType : null),
				SourceId = x.SourceId,
				IsSystemGenerated = x.IsSystemGenerated,
				CreationTime = x.CreationTime,
				CreatorId = x.CreatorId
			}).ToList();

	/// <summary>The late-arrival deduction follows the corrected attendance, so keep the amount that was calculated.</summary>
	internal static string Save(IEnumerable<PayslipCorrectionLine> lines, RunPayrollItem candidate) =>
		JsonSerializer.Serialize(lines.Where(x => x.SourceType != PayrollAdjustmentSourceTypes.LateArrivalSalaryDeduction)
			.Concat(FromDtos(candidate.PayrollAdjustments.Where(x => x.SourceType == PayrollAdjustmentSourceTypes.LateArrivalSalaryDeduction))));

	internal static List<PayrollAdjustmentDto> ToDtos(IEnumerable<PayslipCorrectionLine> lines, PayslipCorrection correction) =>
		ToAdjustments(lines, correction).Select(PayrollRunProjection.ToAdjustmentDto).ToList();

	internal static List<PayrollAdjustment> ToAdjustments(IEnumerable<PayslipCorrectionLine> lines, PayslipCorrection correction) =>
		lines.Select(x => new PayrollAdjustment(x.Id, correction.TenantId, correction.SourceMonth, correction.EmployeeId, x.Name,
			x.Amount, x.IsEarning, x.Reason, x.Description, x.SourceType, x.SourceId, x.IsSystemGenerated, x.EarningComponentId)
		{
			CreationTime = x.CreationTime ?? default,
			CreatorId = x.CreatorId
		}).ToList();

	/// <summary>Replaces the editable lines. Lines posted by other HR features stay as they are.</summary>
	internal static List<PayslipCorrectionLine> Edit(IReadOnlyCollection<PayslipCorrectionLine> current,
		IReadOnlyCollection<PayslipCorrectionLineDto> edits, string monthYear, DateTime now, Guid? actor, Func<Guid> newId, SalaryTdsPolicy? policy = null)
	{
		if (edits.Count > MaximumLines || edits.Any(x => x is null) ||
			edits.Where(x => x.Id.HasValue).GroupBy(x => x.Id).Any(x => x.Count() > 1))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		var existing = current.ToDictionary(x => x.Id);
		var edited = new Dictionary<Guid, PayslipCorrectionLine>();
		foreach (var edit in edits)
		{
			PayslipCorrectionLine? saved = null;
			if (edit.Id is Guid id && !existing.TryGetValue(id, out saved))
				throw new BusinessException(HRErrorCodes.PayslipConflict);
			if (saved?.IsSystemGenerated == true)
				throw new BusinessException(HRErrorCodes.PayrollAdjustmentSystemGeneratedReadOnly);
			var line = Apply(saved, edit, monthYear, now, actor, newId, policy);
			edited.Add(line.Id, line);
		}
		var result = current.Where(x => x.IsSystemGenerated || edited.ContainsKey(x.Id))
			.Select(x => x.IsSystemGenerated ? x : edited[x.Id])
			.Concat(edited.Values.Where(x => !existing.ContainsKey(x.Id))).ToList();
		if (result.Count(x => x.IsIncomeTax) > 1) throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		return result;
	}

	private static PayslipCorrectionLine Apply(PayslipCorrectionLine? saved, PayslipCorrectionLineDto edit, string monthYear,
		DateTime now, Guid? actor, Func<Guid> newId, SalaryTdsPolicy? policy = null)
	{
		var name = edit.Name?.Trim() ?? string.Empty;
		var reason = edit.Reason?.Trim() ?? string.Empty;
		var description = string.IsNullOrWhiteSpace(edit.Description) ? null : edit.Description.Trim();
		if (name.Length is 0 or > 100) throw new BusinessException(HRErrorCodes.PayrollAdjustmentNameRequired);
		if (reason.Length is 0 or > 500 || description?.Length > 1000) throw new BusinessException(HRErrorCodes.PayrollAdjustmentReasonRequired);
		if (edit.Amount is <= 0m or >= 10_000_000_000_000_000m || decimal.Round(edit.Amount, 2) != edit.Amount)
			throw new BusinessException(HRErrorCodes.PayrollAdjustmentAmountInvalid);
		if (!edit.IsEarning && edit.EarningComponentId.HasValue)
			throw new BusinessException(HRErrorCodes.EmployeePayrollInvalidEarningComponent);
		if (saved != null && edit.SalaryTds == null && (!edit.IsManualSalaryTds || saved.SourceType == ReviewedSalaryTds.ManualSourceType) &&
			saved.Name == name && saved.Amount == edit.Amount && saved.IsEarning == edit.IsEarning &&
			saved.EarningComponentId == edit.EarningComponentId && saved.Reason == reason && saved.Description == description)
			return saved;
		// A line calculated from annual inputs needs those inputs again before it can change.
		if (saved?.SourceType == ReviewedSalaryTds.SourceType && edit.SalaryTds == null)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		var source = ReviewedSalaryTds.Classify(name, edit.IsEarning, edit.IsManualSalaryTds, edit.SalaryTds);
		if (saved?.IsIncomeTax == true && source == null)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		string? evidence = null;
		if (edit.SalaryTds is { } input)
		{
			if (edit.IsEarning) throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
			var (year, month, _) = PayrollRunRules.ParseMonth(monthYear);
			evidence = ReviewedSalaryTds.Verify(policy, input, name, edit.Amount, edit.EarningComponentId, year, month);
		}
		return new PayslipCorrectionLine(saved?.Id ?? newId(), name, edit.Amount, edit.IsEarning, reason)
		{
			EarningComponentId = edit.EarningComponentId,
			Description = description,
			SourceType = source,
			CreationTime = saved?.CreationTime ?? now,
			CreatorId = saved == null ? actor : saved.CreatorId,
			SalaryTdsEvidence = evidence
		};
	}

	/// <summary>Paid salary can gain arrears or refunds later, but a new deduction or TDS belongs to the next open payroll.</summary>
	internal static void EnsureAllowedAfterPayment(IReadOnlyCollection<PayslipCorrectionLine> original,
		IReadOnlyCollection<PayslipCorrectionLine> proposed)
	{
		if (!Taxes(original).SequenceEqual(Taxes(proposed)))
			throw new BusinessException(HRErrorCodes.PayslipCorrectionPaidTds);
		// A paid deduction may be reduced or removed. Its original description of the obligation stays fixed.
		var issued = Deductions(original).ToDictionary(x => x.Id);
		if (Deductions(proposed).Any(x => !issued.TryGetValue(x.Id, out var before) || x.Amount > before.Amount || x.Name != before.Name))
			throw new BusinessException(HRErrorCodes.PayslipCorrectionPaidDeduction);

		static IEnumerable<PayslipCorrectionLine> Taxes(IEnumerable<PayslipCorrectionLine> lines) =>
			lines.Where(x => x.IsIncomeTax).OrderBy(x => x.Id);
		static IEnumerable<PayslipCorrectionLine> Deductions(IEnumerable<PayslipCorrectionLine> lines) =>
			lines.Where(x => !x.IsEarning && !x.IsSystemGenerated);
	}
}
