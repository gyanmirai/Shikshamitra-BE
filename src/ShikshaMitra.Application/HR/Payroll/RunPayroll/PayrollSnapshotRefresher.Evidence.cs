using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSnapshotRefresher
{
	private async Task AddStatutoryAndSettlementEvidenceAsync(
		List<RunPayrollItem> computedItems, PayrollComputationInputs inputs, string internalMonthYear, int year, int month)
	{
		// Keep the ESIC blocker even when another policy forced the setup-only row.
		foreach (var item in computedItems)
			if (inputs.MissingEsiPolicy.Contains(item.EmployeeId))
				item.IssueCodes.Add(IssueCodes.EsiPolicyRequired);

		var pfMonth = new DateTime(year, month, DateTime.DaysInMonth(year, month));
		var pfMemberHistory = inputs.PfHandledExternally ? new Dictionary<Guid, bool>() :
			await pfEligibilityResolver.GetMemberHistoryAsync(computedItems.Select(x => x.EmployeeId).ToList(), pfMonth);
		foreach (var item in computedItems.Where(x => !x.IsLocked))
		{
			var resolution = inputs.CompensationByEmployee.GetValueOrDefault(item.EmployeeId);
			var wages = resolution?.Components.Where(x => x.IsEarning && !x.IsTemp &&
				x.SemanticType is Templates.PayrollComponentSemanticType.Basic or Templates.PayrollComponentSemanticType.DearnessAllowance).Sum(x => x.Amount) ?? 0m;
			var declaration = PfEligibilityResolver.Declaration(resolution?.Revision);
			var applyPf = inputs.ApplicationProfiles.GetValueOrDefault(item.EmployeeId)?.ApplyPf != false;
			var decision = PfEligibilityCalculator.Calculate(resolution?.Revision.GrossSalary ?? (decimal) item.FullGrossSalary, wages,
				inputs.PfCoverage?.IsCovered, declaration, pfMemberHistory.GetValueOrDefault(item.EmployeeId), applyPf && item.ProvidentFundRuleId.HasValue, pfMonth, inputs.PfHandledExternally);
			item.PfEligibilityDetailsJson = System.Text.Json.JsonSerializer.Serialize(decision);
			if (item.StatutoryApplicationJson != null)
			{
				var application = System.Text.Json.JsonSerializer.Deserialize<PayrollStatutoryApplication>(item.StatutoryApplicationJson)!;
				application = application with
				{
					ProvidentFund = application.ProvidentFund with
					{ Eligible = decision.Status is "MANDATORY" or "CONTINUING_MEMBER" || application.ProvidentFund.Eligible }
				};
				item.StatutoryApplicationJson = System.Text.Json.JsonSerializer.Serialize(application);
			}
			if (decision.IssueCode != null)
			{
				// Saving a disabled profile cannot exempt an internally covered mandatory member at lock.
				var issue = !applyPf && !decision.EnrollmentRequired && decision.IssueCode == "PF_MEMBERSHIP_REVIEW_REQUIRED"
					? "PF_APPLY_DISABLED" : decision.IssueCode;
				if (!item.IssueCodes.Contains(issue)) item.IssueCodes.Add(issue);
			}
		}
		var settlementEmployees = computedItems.Select(x => x.EmployeeId).ToList();
		var settlements = (await payslipCorrections.GetListAsync(x => x.Status == "APPLIED" &&
			x.SettlementMonth == internalMonthYear && settlementEmployees.Contains(x.EmployeeId)))
			.ToLookup(x => x.EmployeeId);
		foreach (var item in computedItems)
			foreach (var settlement in settlements[item.EmployeeId].OrderBy(x => x.CompletedAt).ThenBy(x => x.Id))
				PayslipSettlementProjection.Apply(item, settlement);
		await rehirePay.AddIssuesAsync(computedItems, internalMonthYear, year, month);
	}

	private static (PayrollBasisDaysResult Basis, Dictionary<DateOnly, decimal> WorkingUnitsByDate) ResolveFrozenBasis(
		FrozenPayrollAttendanceBasis frozenBasis, Employee employee)
	{
		if (!frozenBasis.Days.Any(day => day.EmploymentEligible))
			throw FrozenPayrollAttendanceBasis.Invalid();
		var lastDay = frozenBasis.Days.Where(day => day.EmploymentEligible).Max(day => day.Date);
		lastDay = CorrectedLastDay(employee, lastDay);
		var workingUnitsByDate = frozenBasis.Days.ToDictionary(day => day.Date, day => day.MaximumPayableUnits);
		var basis = new PayrollBasisDaysResult(frozenBasis.BasisDays, frozenBasis.DayCalculationMode,
			frozenBasis.UsedDefaultDayCalculation, WorkingUnitsByDate: workingUnitsByDate)
		{
			EmploymentEndDate = lastDay
		};
		return (basis, workingUnitsByDate);
	}

	/// <summary>An exit entered after payment ends the corrected pay on the recorded last day, even before the month began.</summary>
	private static DateOnly CorrectedLastDay(Employee employee, DateOnly lastDay) =>
		employee.EmployeeStatusType is not (null or EmployeeStatusType.Active) && employee.StatusEffectiveDate is { } exit && exit < lastDay
			? exit : lastDay;
}
