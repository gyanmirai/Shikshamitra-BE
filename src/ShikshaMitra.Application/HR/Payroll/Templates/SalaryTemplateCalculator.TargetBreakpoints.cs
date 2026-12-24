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
	private static void AddEsiCoverageBreakpoints(
		ISet<decimal> breakpoints,
		decimal upperBound,
		IReadOnlyList<SalaryTemplateRule> rules,
		IReadOnlyDictionary<Guid, SalaryTemplateComponent> components,
		TemplatePfRule? pfRule,
		IReadOnlyList<ProfessionalTax> slabs,
		SalaryTemplateEsiEvaluationContext? esiContext)
	{
		if (esiContext == null || upperBound <= 0.01m)
		{
			return;
		}

		const int samples = 128;
		decimal? previousGross = null;
		bool? previousCoverage = null;
		for (var index = 0; index <= samples; index++)
		{
			var gross = Round(0.01m + (upperBound - 0.01m) * index / samples);
			var evaluation = TryEvaluateGross(gross, rules, components, pfRule, slabs, esiContext);
			if (evaluation?.EmployeeStateInsurance == null)
			{
				continue;
			}

			var coverage = evaluation.EmployeeStateInsurance.IsCovered;
			if (previousCoverage.HasValue && previousCoverage.Value != coverage && previousGross.HasValue)
			{
				var low = ToPaise(previousGross.Value);
				var high = ToPaise(gross);
				while (low < high)
				{
					var mid = low + (high - low) / 2;
					var midEvaluation = TryEvaluateGross(FromPaise(mid), rules, components, pfRule, slabs, esiContext);
					if (midEvaluation?.EmployeeStateInsurance?.IsCovered == previousCoverage.Value)
					{
						low = mid + 1;
					}
					else
					{
						high = mid;
					}
				}

				AddBreakpoint(breakpoints, FromPaise(low), upperBound);
			}

			previousGross = gross;
			previousCoverage = coverage;
		}
	}

	private static void AddCandidate(
		IDictionary<decimal, SalaryTemplateEvaluation> candidates,
		decimal gross,
		IReadOnlyList<SalaryTemplateRule> rules,
		IReadOnlyDictionary<Guid, SalaryTemplateComponent> components,
		TemplatePfRule? pfRule,
		IReadOnlyList<ProfessionalTax> slabs,
		SalaryTemplateEsiEvaluationContext? esiContext)
	{
		var evaluation = TryEvaluateGross(gross, rules, components, pfRule, slabs, esiContext);
		if (evaluation != null)
		{
			candidates[gross] = evaluation;
		}
	}

	private static void AddBreakpoint(ISet<decimal> breakpoints, decimal value, decimal upperBound)
	{
		var rounded = Round(value);
		if (rounded >= 0.01m && rounded <= upperBound)
		{
			breakpoints.Add(rounded);
		}
	}
}
