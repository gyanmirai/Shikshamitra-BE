using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.Templates;

internal static partial class SalaryTemplateCalculator
{
	private static decimal SolveGross(
		SalaryInputBasis inputBasis,
		decimal target,
		IReadOnlyList<SalaryTemplateRule> rules,
		IReadOnlyDictionary<Guid, SalaryTemplateComponent> components,
		ProvidentFund? pfRule,
		IReadOnlyList<ProfessionalTax> slabs,
		SalaryTemplateEsiEvaluationContext? esiContext)
	{
		var upperBound = inputBasis == SalaryInputBasis.EmployerCost
			? Round(target)
			: Round(Math.Min(100_000_000m, Math.Max(target * 2m + 100_000m, target + 1_000_000m)));
		var (allocationMinimum, allocationMaximum) = SalaryTemplateAllocation.GetGrossBounds(rules, upperBound);
		if (allocationMinimum > allocationMaximum)
		{
			throw TargetNotSolvable(inputBasis, target, rules);
		}
		var breakpoints = new SortedSet<decimal> { allocationMinimum, allocationMaximum };
		foreach (var slab in slabs)
		{
			AddBreakpoint(breakpoints, slab.FromSalary, upperBound);
			if (slab.ToSalary.HasValue)
			{
				AddBreakpoint(breakpoints, slab.ToSalary.Value + 0.01m, upperBound);
			}
		}

		AddEsiCoverageBreakpoints(
			breakpoints,
			upperBound,
			rules,
			components,
			pfRule,
			slabs,
			esiContext);

		var candidates = new Dictionary<decimal, SalaryTemplateEvaluation>();
		var boundaries = breakpoints.Where(x => x >= allocationMinimum && x <= allocationMaximum).OrderBy(x => x).ToList();
		AddCandidate(candidates, allocationMinimum, rules, components, pfRule, slabs, esiContext);
		for (var index = 0; index < boundaries.Count - 1; index++)
		{
			var low = boundaries[index];
			var high = boundaries[index + 1];
			AddCandidate(candidates, low, rules, components, pfRule, slabs, esiContext);
			AddCandidate(candidates, high, rules, components, pfRule, slabs, esiContext);

			var lowPaise = ToPaise(low);
			var highPaise = ToPaise(high);
			while (lowPaise <= highPaise)
			{
				var midPaise = lowPaise + (highPaise - lowPaise) / 2;
				var midGross = FromPaise(midPaise);
				var evaluation = TryEvaluateGross(midGross, rules, components, pfRule, slabs, esiContext, allowUnallocated: true);
				if (evaluation == null)
				{
					lowPaise = midPaise + 1;
					continue;
				}

				AddCandidate(candidates, midGross, rules, components, pfRule, slabs, esiContext);
				var achieved = inputBasis == SalaryInputBasis.TakeHome ? evaluation.Net : evaluation.EmployerCost;
				if (inputBasis == SalaryInputBasis.TakeHome)
				{
					if (achieved >= target)
					{
						highPaise = midPaise - 1;
					}
					else
					{
						lowPaise = midPaise + 1;
					}
				}
				else if (achieved <= target)
				{
					lowPaise = midPaise + 1;
				}
				else
				{
					highPaise = midPaise - 1;
				}
			}

			// Next-higher-rupee ESI creates small downward steps in take-home pay.
			// Check both sides rather than assuming a globally monotone cent-level function.
			var roundingWindow = esiContext == null ? 2 : 200;
			for (var paise = Math.Max(ToPaise(low), highPaise - roundingWindow); paise <= Math.Min(ToPaise(high), lowPaise + roundingWindow); paise++)
			{
				AddCandidate(candidates, FromPaise(paise), rules, components, pfRule, slabs, esiContext);
			}
		}

		var feasible = candidates.Values.Where(evaluation => inputBasis == SalaryInputBasis.TakeHome
			? evaluation.Net >= target
			: evaluation.EmployerCost <= target).ToList();
		if (!rules.Any(x => x.FormulaType == SalaryTemplateFormulaType.RemainderOfGross))
		{
			feasible = feasible.Where(x => Math.Abs(Round((inputBasis == SalaryInputBasis.TakeHome ? x.Net : x.EmployerCost) - target)) <= 0.01m).ToList();
		}
		if (feasible.Count == 0)
		{
			throw TargetNotSolvable(inputBasis, target, rules);
		}

		return inputBasis == SalaryInputBasis.TakeHome
			? feasible.OrderBy(x => x.Gross).ThenBy(x => x.Net - target).First().Gross
			: feasible.OrderByDescending(x => x.Gross).ThenBy(x => target - x.EmployerCost).First().Gross;
	}

	private static BusinessException TargetNotSolvable(SalaryInputBasis basis, decimal target,
		IReadOnlyList<SalaryTemplateRule> rules)
	{
		var fixedEarnings = rules.Where(x => x.LineKind == SalaryTemplateLineKind.Earning &&
			x.FormulaType == SalaryTemplateFormulaType.FixedAmount).Sum(x => Round(x.Value ?? 0m));
		var fixedExceedsCost = basis == SalaryInputBasis.EmployerCost && fixedEarnings > target;
		return new BusinessException(HRErrorCodes.CompensationTargetNotSolvable)
			.WithData("salaryBasis", basis.ToString())
			.WithData("target", target)
			.WithData("fixedEarnings", fixedEarnings)
			.WithData("reason", fixedExceedsCost ? "FIXED_EARNINGS_EXCEED_EMPLOYER_COST" : "EARNINGS_CANNOT_RECONCILE")
			.WithData("field", "monthlyAmount")
			.WithData("relatedField", "rules")
			.WithData("message", fixedExceedsCost
				? FormattableString.Invariant($"Fixed earnings total INR {fixedEarnings:0.00}, exceeding the monthly cost to school of INR {target:0.00} by INR {fixedEarnings - target:0.00}, before employer PF/ESIC contributions. Reduce the fixed earning amounts or set a target that matches earnings plus applicable employer contributions. Employee deductions do not reduce employer cost.")
				: "The monthly target cannot be reached with these earning rules and applicable employer contributions. Review the amount and earning rules together: earnings must equal gross, and cost to school must include employer PF/ESIC contributions. Fixed earnings cannot scale automatically; use an explicit remainder earning only if the salary should vary with the target.");
	}

	private static SalaryTemplateEvaluation? TryEvaluateGross(
		decimal gross,
		IReadOnlyList<SalaryTemplateRule> rules,
		IReadOnlyDictionary<Guid, SalaryTemplateComponent> components,
		ProvidentFund? pfRule,
		IReadOnlyList<ProfessionalTax> slabs,
		SalaryTemplateEsiEvaluationContext? esiContext,
		bool allowUnallocated = false)
	{
		try
		{
			return EvaluateGross(gross, rules, components, pfRule, slabs, esiContext: esiContext, allowUnallocated: allowUnallocated);
		}
		catch (BusinessException exception) when (exception.Code is "HR:Payroll:SalaryTemplateEarningsExceedGross" or HRErrorCodes.SalaryTemplateAllocationMismatch)
		{
			return null;
		}
	}

	private static long ToPaise(decimal value) => decimal.ToInt64(Round(value) * 100m);

	private static decimal FromPaise(long value) => value / 100m;
}
