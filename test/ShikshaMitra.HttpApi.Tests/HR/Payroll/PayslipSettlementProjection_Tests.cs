using System;
using System.Text.Json;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Statutory;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class PayslipSettlementProjection_Tests
{
	[Theory]
	[InlineData(10500, 79, 342, 10421, 10842)]
	[InlineData(9500, 72, 309, 9428, 9809)]
	[InlineData(10000, 75, 325, 9925, 10325)]
	public void Signed_source_differences_reconcile_without_proration_or_target_statutory_reassessment(
		decimal earnings, decimal deductions, decimal employer, decimal expectedNet, decimal expectedCost)
	{
		var correction = Correction(earnings, deductions, employer);
		var target = Target();
		PayslipSettlementProjection.Apply(target, correction);
		((decimal)target.NetPay).ShouldBe(expectedNet);
		((decimal)target.EmployerCost).ShouldBe(expectedCost);
		target.GrossSalary.ShouldBe(10000);
		target.EmployeeStateInsuranceWages.ShouldBe(10000);
		target.EarningComponents.ShouldAllBe(x => x.Amount >= 0);
		target.DeductionComponents.ShouldAllBe(x => x.Amount >= 0);
		var recalculated = Target();
		PayslipSettlementProjection.Apply(recalculated, correction);
		recalculated.NetPay.ShouldBe(target.NetPay);
	}
	[Fact]
	public void Source_insurance_cannot_be_recovered_from_unrelated_current_wages()
	{
		Should.Throw<BusinessException>(() => PayslipSettlementProjection.Apply(Target(), Correction(10000, 100, 325)))
			.Data["reason"].ShouldNotBeNull();
	}
	[Fact]
	public void Recovery_rejects_aggregate_deductions_over_half_the_target_wages()
	{
		var error = Should.Throw<BusinessException>(() => PayslipSettlementProjection.Apply(Target(), Correction(4000, 30, 130)));
		error.Code.ShouldBe(HRErrorCodes.PayslipSettlementInvalid);
		error.Data["reason"].ShouldNotBeNull();
	}
	[Fact]
	public void Recovery_does_not_infer_a_legal_wage_base_from_unclassified_earnings()
	{
		var target = Target();
		target.EarningComponents[0].WageTreatment = "Unclassified";
		Should.Throw<BusinessException>(() => PayslipSettlementProjection.Apply(target, Correction(9500, 72, 309)))
			.Data["reason"].ShouldNotBeNull();
	}
	[Fact]
	public void Renaming_a_component_creates_no_recovery_and_keeps_the_original_evidence()
	{
		var correction = Correction(10000, 75, 325, candidate =>
		{
			candidate.EarningComponents[0].Name = "Core pay";
			candidate.DeductionComponents[0].Name = "Health contribution";
			candidate.EmployerContributions[0].Name = "School share";
		});
		PayslipSettlementProjection.Differences(correction).ShouldBeEmpty();
		correction.OriginalSnapshotJson.ShouldContain("Basic");
	}
	[Fact]
	public void Older_employer_contributions_need_a_frozen_scheme_rule_and_matching_amount()
	{
		var application = new PayrollStatutoryApplication(new(),
			PayrollSchemeApplication.Decide("PF", false, null, false, 0, 0),
			PayrollSchemeApplication.Decide("ESI", true, null, true, 75m, 325m));
		void Legacy(RunPayrollItem row)
		{
			row.EmployerContributions[0].SourceLineId = null;
			row.EmployerContributions[0].Name = "Historical label";
			row.StatutoryApplicationJson = JsonSerializer.Serialize(application);
		}
		var missing = Correction(10000, 75, 325, originalEdit: Legacy);
		Should.Throw<BusinessException>(() => PayslipSettlementProjection.Differences(missing))
			.Code.ShouldBe(HRErrorCodes.PayslipSettlementInvalid);
		var recorded = Correction(10000, 75, 325, candidate => candidate.EmployerContributions[0].SemanticType = "EmployerStateInsurance",
			original => { Legacy(original); original.EmployeeStateInsuranceRuleId = Insurance; });
		PayslipSettlementProjection.Differences(recorded).ShouldBeEmpty();
	}
	[Fact]
	public void Duplicate_or_missing_source_identity_cannot_be_matched_by_name()
	{
		var unidentified = Correction(10000, 75, 325, candidate => candidate.EarningComponents[0].ComponentId = null);
		Should.Throw<BusinessException>(() => PayslipSettlementProjection.Differences(unidentified))
			.Code.ShouldBe(HRErrorCodes.PayslipSettlementInvalid);
		var duplicate = Correction(10000, 75, 325, candidate => candidate.EarningComponents.Add(new()
			{ ComponentId = Basic, Name = "Different label" }));
		Should.Throw<BusinessException>(() => PayslipSettlementProjection.Differences(duplicate))
			.Code.ShouldBe(HRErrorCodes.PayslipSettlementInvalid);
	}
	[Fact]
	public void Identically_named_adjustments_keep_their_own_identity_and_cannot_cancel_a_recovery()
	{
		var first = Guid.NewGuid();
		var second = Guid.NewGuid();
		var correction = Correction(10000, 75, 325, candidate =>
		{
			candidate.EarningComponents[0].Amount -= 500;
			candidate.EarningComponents.Add(new() { SourceLineId = first, Name = "Basic", IsTemp = true, Amount = 250 });
			candidate.EarningComponents.Add(new() { SourceLineId = second, Name = "Basic", IsTemp = true, Amount = 250 });
		});
		PayslipSettlementProjection.Differences(correction).Count.ShouldBe(3);
		var target = Target();
		target.EarningComponents[0].Name = "Contract pay";
		PayslipSettlementProjection.Apply(target, correction);
		target.DeductionComponents[1].Amount.ShouldBe(500m);
		target.DeductionComponents[1].ComponentId.ShouldBe(Basic);
		target.NetPay.ShouldBe(9925m);
	}
	private static readonly Guid Basic = Guid.NewGuid();
	private static readonly Guid Insurance = Guid.NewGuid();
	private static RunPayrollItem Target() => new() {
		GrossSalary = 10000, NetPay = 9925, TotalDeduction = 75, EmployerCost = 10325, EmployerContributionTotal = 325,
		EmployeeStateInsuranceWages = 10000,
		EarningComponents = [new() { ComponentId = Basic, Name = "Basic", Amount = 10000, WageTreatment = "Included" }],
		DeductionComponents = [new() { ComponentId = Insurance, Name = "ESI", Amount = 75 }],
		EmployerContributions = [new() { SourceLineId = Insurance, Name = "ESI", Amount = 325 }] };
	private static PayslipCorrection Correction(decimal earnings, decimal deductions, decimal employer,
		Action<RunPayrollItem>? edit = null, Action<RunPayrollItem>? originalEdit = null)
	{
		var original = Target();
		originalEdit?.Invoke(original);
		var json = JsonSerializer.Serialize(new { original.NetPay, original.TotalDeduction, original.EmployerCost,
			original.StatutoryApplicationJson, original.EmployeeStateInsuranceRuleId, original.ProvidentFundRuleId,
			EarningComponentsJson = JsonSerializer.Serialize(original.EarningComponents),
			DeductionComponentsJson = JsonSerializer.Serialize(original.DeductionComponents),
			EmployerContributionsJson = JsonSerializer.Serialize(original.EmployerContributions) });
		var correction = new PayslipCorrection(Guid.NewGuid(), new PayslipDocument(Guid.NewGuid(), Guid.NewGuid(),
			Guid.NewGuid(), Guid.NewGuid(), "2026-03", 1, DateTime.UtcNow, Guid.NewGuid(), "{}", [1]), Guid.NewGuid(),
			"Synthetic settlement", Guid.NewGuid(), json);
		var candidate = Target();
		candidate.EarningComponents[0].Amount = earnings;
		candidate.DeductionComponents[0].Amount = deductions;
		candidate.EmployerContributions[0].Amount = employer;
		candidate.NetPay = (earnings - deductions);
		candidate.TotalDeduction = deductions;
		candidate.EmployerCost = (earnings + employer);
		edit?.Invoke(candidate);
		correction.Calculate("[]", "[]", JsonSerializer.Serialize(candidate), Guid.NewGuid(), Guid.NewGuid());
		return correction;
	}
}
