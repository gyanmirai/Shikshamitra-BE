using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

internal static partial class PayrollRunItemBuilder
{
	private static CompensationProjection? BuildCompensationProjection(
		EmployeeCompensationRevision? revision,
		IReadOnlyList<EmployeePayrollComponent> components,
		PayrollStatutoryRuleSet? statutoryRules)
	{
		if (revision == null)
		{
			return null;
		}

		var recurringComponents = components.Where(x => !x.IsTemp).ToList();
		var normalized = PayrollComputation.Calculate(
			presentDays: 1,
			halfWorkingDays: 0,
			payableDays: 1m,
			basisDays: 1m,
			recurringComponents,
			statutoryRules);
		var normalizedProtectedAmount = revision.ProtectionPolicy switch
		{
			ShikshaMitra.HR.Payroll.Templates.CompensationProtectionPolicy.ProtectTakeHome => normalized.NetPay,
			ShikshaMitra.HR.Payroll.Templates.CompensationProtectionPolicy.ProtectEmployerCost => normalized.GrossSalary + normalized.EmployerContributionTotal,
			_ => normalized.GrossSalary
		};
		var difference = Math.Round(
			normalizedProtectedAmount - revision.ProtectedMonthlyAmount,
			2,
			MidpointRounding.AwayFromZero);
		var expectedChange = false;
		if (normalized.StatutoryApplication != null)
		{
			var previous = JsonSerializer.Deserialize<ShikshaMitra.HR.Payroll.Templates.SalaryTemplateCalculationDto>(revision.CalculationSnapshotJson)!;
			expectedChange = ShikshaMitra.HR.Payroll.Templates.CompensationStatutoryVariance.IsExplained(previous,
				normalized.StatutoryApplication, revision.ProtectionPolicy, difference);
		}
		return new CompensationProjection(normalizedProtectedAmount, difference, Math.Abs(difference) > 0.01m, expectedChange);
	}

	private static string ToContractEnum(string value) =>
		string.Concat(value.Select((character, index) => index > 0 && char.IsUpper(character) ? "_" + character : character.ToString()))
			.ToUpperInvariant();

	private sealed record CompensationProjection(
		decimal NormalizedProtectedAmount,
		decimal Difference,
		bool HasVariance, bool ExpectedApplicationChange);
}
