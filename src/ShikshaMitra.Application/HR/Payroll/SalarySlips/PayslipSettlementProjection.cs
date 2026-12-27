using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Frozen source-period differences, applied after the target's ordinary statutory calculation.</summary>
internal static class PayslipSettlementProjection
{
	internal sealed record Difference(string Kind, string Identity, RunPayrollComponentItem Source, decimal Amount);

	internal static List<Difference> Differences(PayslipCorrection correction)
	{
		using var original = JsonDocument.Parse(correction.OriginalSnapshotJson);
		var candidate = JsonSerializer.Deserialize<RunPayrollItem>(correction.CandidateJson!)
			?? throw new BusinessException(HRErrorCodes.PayslipConflict);
		var differences = new List<Difference>();
		Add("EARNING", "EarningComponentsJson", candidate.EarningComponents);
		Add("DEDUCTION", "DeductionComponentsJson", candidate.DeductionComponents);
		Add("EMPLOYER", "EmployerContributionsJson", candidate.EmployerContributions);
		var net = Money(candidate.NetPay) - original.RootElement.GetProperty("NetPay").GetDecimal();
		if (differences.Where(x => x.Kind == "EARNING").Sum(x => x.Amount) -
			differences.Where(x => x.Kind == "DEDUCTION").Sum(x => x.Amount) != net)
			throw new BusinessException(HRErrorCodes.PayslipSettlementInvalid).WithData("reason", "Source component differences do not reconcile with source net pay.");
		return differences;

		void Add(string kind, string field, List<RunPayrollComponentItem> revised)
		{
			var previous = JsonSerializer.Deserialize<List<RunPayrollComponentItem>>(original.RootElement.GetProperty(field).GetString()!)!;
			if (kind == "EMPLOYER")
			{
				var source = original.RootElement;
				RestoreEmployerIdentity(previous, source.TryGetProperty("StatutoryApplicationJson", out var recorded) ? recorded.GetString() : null,
					Rule("ProvidentFundRuleId"), Rule("EmployeeStateInsuranceRuleId"));
				RestoreEmployerIdentity(revised, candidate.StatutoryApplicationJson, candidate.ProvidentFundRuleId, candidate.EmployeeStateInsuranceRuleId);
				Guid? Rule(string name) => source.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
					value.TryGetGuid(out var id) ? id : null;
			}
			var old = Index(previous);
			var next = Index(revised);
			foreach (var identity in old.Keys.Union(next.Keys).Order(StringComparer.Ordinal))
			{
				var before = old.GetValueOrDefault(identity);
				var after = next.GetValueOrDefault(identity);
				var difference = Money(after?.Amount ?? 0) - Money(before?.Amount ?? 0);
				if (difference != 0) differences.Add(new(kind, identity, before ?? after!, difference));
			}
		}
	}

	// Older employer lines had no ID. Rebuild only the exact PF-then-ESI sequence documented by the
	// source calculation, with its frozen scheme decisions, rule IDs and amounts. Never match by amount alone.
	private static void RestoreEmployerIdentity(List<RunPayrollComponentItem> lines, string? applicationJson, Guid? pfRule, Guid? esiRule)
	{
		if (lines.Count == 0 || applicationJson == null ||
			lines.Any(x => x.IsTemp || x.ClassificationVersion != null || x.SemanticType != null || x.SourceLineId.HasValue)) return;
		var application = JsonSerializer.Deserialize<PayrollStatutoryApplication>(applicationJson);
		if (application == null) return;
		var expected = new List<(Guid? Rule, string Type, decimal Amount)>();
		if (application.ProvidentFund is { Scheme: "PF", AppliedEmployerAmount: > 0m } pf)
			expected.Add((pfRule, "EmployerProvidentFund", pf.AppliedEmployerAmount));
		if (application.EmployeeStateInsurance is { Scheme: "ESI", AppliedEmployerAmount: > 0m } esi)
			expected.Add((esiRule, "EmployerStateInsurance", esi.AppliedEmployerAmount));
		if (expected.Any(x => x.Rule == null || x.Rule == Guid.Empty) || expected.Select(x => x.Amount).Distinct().Count() != expected.Count ||
			!expected.Select(x => x.Amount).SequenceEqual(lines.Select(x => x.Amount))) return;
		for (var i = 0; i < lines.Count; i++)
		{
			lines[i].SourceLineId = expected[i].Rule;
			lines[i].SemanticType = expected[i].Type;
		}
	}

	private static Dictionary<string, RunPayrollComponentItem> Index(List<RunPayrollComponentItem> lines)
	{
		var result = new Dictionary<string, RunPayrollComponentItem>();
		foreach (var line in lines)
		{
			// Separate repeated adjustments against the same component. A transient scheme may have no master row.
			var identity = line switch
			{
				{ IsTemp: true, SourceLineId: Guid id } when id != Guid.Empty => $"adjustment:{id:N}",
				{ IsTemp: false, SemanticType: "EmployeeStateInsurance" or "EmployeeProvidentFund" or "ProfessionalTax"
					or "EmployerStateInsurance" or "EmployerProvidentFund" } => $"scheme:{line.SemanticType}",
				{ IsTemp: false, ComponentId: Guid id } when id != Guid.Empty => $"component:{id:N}",
				{ IsTemp: false, SourceLineId: Guid id } when id != Guid.Empty => $"source:{id:N}",
				_ => null
			};
			if (identity == null || !result.TryAdd(identity, line))
				throw new BusinessException(HRErrorCodes.PayslipSettlementInvalid)
					.WithData("reason", "The source payroll has missing or ambiguous component identities. Review the source evidence before settling.");
		}
		return result;
	}

	internal static void Apply(RunPayrollItem target, PayslipCorrection correction)
	{
		var differences = Differences(correction);
		var sourceEarnings = differences.Where(x => x.Kind == "EARNING").Sum(x => x.Amount);
		var sourceDeductions = differences.Where(x => x.Kind == "DEDUCTION").Sum(x => x.Amount);
		// Social Security Code s31: never collect source-period employee insurance from unrelated target wages.
		// Additional source-period deductions must be funded by the source-period arrears being paid here.
		if (differences.Where(x => x.Kind == "DEDUCTION" && x.Amount > 0).Sum(x => x.Amount) > Math.Max(0, sourceEarnings))
			throw new BusinessException(HRErrorCodes.PayslipSettlementInvalid).WithData("reason", "Source-period deductions exceed the corresponding arrears. Resolve statutory recovery before settlement.");
		var recovery = differences.Where(x => x.Kind == "EARNING" && x.Amount < 0).Sum(x => -x.Amount);
		var newDeductions = differences.Where(x => x.Kind == "DEDUCTION" && x.Amount > 0).Sum(x => x.Amount) + recovery;
		// Only known wage components support automatic recovery. Never guess a statutory wage base from CTC.
		if (recovery > 0)
		{
			var wages = StatutoryRecoveryWages(target.EarningComponents);
			if (Money(target.TotalDeduction) + newDeductions > wages / 2m)
				throw new BusinessException(HRErrorCodes.PayslipSettlementInvalid).WithData("reason", "This settlement exceeds the 50% wage-period deduction limit. Select a payroll with sufficient recoverable wages.");
		}
		var beforeNet = Money(target.NetPay);
		var beforeCost = Money(target.EmployerCost);
		foreach (var delta in differences)
		{
			var key = Encoding.UTF8.GetBytes($"{correction.Id:N}|{delta.Kind}|{delta.Identity}");
			var line = new RunPayrollComponentItem {
				SourceLineId = new Guid(SHA256.HashData(key).AsSpan(0, 16)),
				ComponentId = delta.Source.ComponentId, ClassificationVersion = 1,
				SemanticType = delta.Kind == "DEDUCTION" && delta.Amount > 0 ? delta.Source.SemanticType : "Settlement",
				Name = $"{delta.Source.Name} ({correction.SourceMonth} correction)", Amount = Math.Abs(delta.Amount), IsTemp = true,
				Description = $"Source document {correction.SourceDocumentId}; correction {correction.Id}; {delta.Kind} difference {delta.Amount:0.00}" };
			if (delta.Kind == "EMPLOYER")
			{
				line.Amount = delta.Amount;
				target.EmployerContributions.Add(line);
			}
			else if ((delta.Kind == "EARNING" && delta.Amount > 0) || (delta.Kind == "DEDUCTION" && delta.Amount < 0))
				target.EarningComponents.Add(line);
			else target.DeductionComponents.Add(line);
		}
		target.TotalDeduction = target.DeductionComponents.Sum(x => Money(x.Amount));
		target.NetPay = (target.EarningComponents.Sum(x => Money(x.Amount)) - Money(target.TotalDeduction));
		target.EmployerContributionTotal = target.EmployerContributions.Sum(x => Money(x.Amount));
		target.EmployerCost = (beforeCost + sourceEarnings + differences.Where(x => x.Kind == "EMPLOYER").Sum(x => x.Amount));
		if (Money(target.NetPay) != beforeNet + sourceEarnings - sourceDeductions || target.NetPay < 0)
			throw new BusinessException(HRErrorCodes.PayslipSettlementInvalid).WithData("reason", "Settlement cannot reconcile within the selected payroll.");
		target.NetPayDelta = target.PreviousMonthNetPay.HasValue ? target.NetPay - target.PreviousMonthNetPay.Value : null;
		target.NetPayDeltaPercent = target.PreviousMonthNetPay is not (null or 0)
			? target.NetPayDelta / target.PreviousMonthNetPay.Value * 100 : null;
	}

	private static decimal StatutoryRecoveryWages(List<RunPayrollComponentItem> components)
	{
		decimal included = 0, excluded = 0;
		// Cash correction refunds/arrears do not enlarge the target's regular wage-period recovery limit.
		foreach (var component in components.Where(x => !x.IsTemp && x.Amount != 0))
		{
			switch (component.WageTreatment)
			{
				case nameof(StatutoryWageTreatment.Included):
					included += Money(component.Amount); break;
				case nameof(StatutoryWageTreatment.SpecifiedExclusion):
					excluded += Money(component.Amount); break;
				default:
					throw new BusinessException(HRErrorCodes.PayslipSettlementInvalid).WithData("reason", "The selected payroll has earnings without a verified wage-recovery classification. Resolve wage classifications before recovery.");
			}
		}
		return Math.Max(included, (included + excluded) / 2m);
	}
	private static decimal Money(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
