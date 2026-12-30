using System;
using System.Collections.Generic;
using System.Text.Json;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Statutory;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class PayslipCorrectionLines_Tests
{
	private static readonly Guid Actor = Guid.NewGuid();
	private static readonly SalaryTdsPolicy Policy = new SalaryTdsRule(Guid.NewGuid(), 2026, 1, new DateOnly(2026, 4, 1),
		new SalaryTdsSchedule(75000m, 1200000m, .04m, 5075000m,
			[new(0, 0), new(400000, .05m), new(800000, .10m), new(1200000, .15m),
			 new(1600000, .20m), new(2000000, .25m), new(2400000, .30m)])).Read()!;
	private static readonly SalaryTdsInput Inputs = new(1675000m, 24800m, true, Policy.Id);

	[Fact]
	public void Tds_from_annual_inputs_is_checked_and_cannot_change_without_them()
	{
		// Annual tax 124800 less 24800 already withheld, across June through March.
		var saved = Edit([], new PayslipCorrectionLineDto { Name = "TDS", Amount = 10000m, Reason = "Salary income", SalaryTds = Inputs })
			.ShouldHaveSingleItem();
		saved.SourceType.ShouldBe("SALARY_TDS");
		saved.CreatorId.ShouldBe(Actor);
		saved.SalaryTdsEvidence!.ShouldContain("1675000");

		var unchanged = new PayslipCorrectionLineDto { Id = saved.Id, Name = "TDS", Amount = 10000m, Reason = "Salary income" };
		Edit([saved], unchanged).ShouldHaveSingleItem().ShouldBe(saved);
		unchanged.Amount = 9000m;
		Rejects([saved], HRErrorCodes.SalaryTdsReviewRequired, unchanged);
		unchanged.SalaryTds = Inputs;
		Rejects([saved], HRErrorCodes.SalaryTdsReviewRequired, unchanged);
		Rejects([], HRErrorCodes.SalaryTdsReviewRequired,
			new PayslipCorrectionLineDto { Name = "TDS", Amount = 10000m, IsEarning = true, Reason = "Salary income", SalaryTds = Inputs });
	}

	[Fact]
	public void Calculated_correction_requires_the_previewed_rule_even_if_the_amount_matches()
	{
		var line = new PayslipCorrectionLineDto { Name = "TDS", Amount = 10000m, Reason = "Salary income", SalaryTds = Inputs };
		Should.Throw<BusinessException>(() =>
			PayslipCorrectionLines.Edit([], [line], "2026-06", new DateTime(2026, 6, 30), Actor, Guid.NewGuid, null))
			.Code.ShouldBe(HRErrorCodes.SalaryTdsReviewRequired);
		line.SalaryTds = Inputs with { RuleId = Guid.NewGuid() };
		Rejects([], HRErrorCodes.SalaryTdsReviewRequired, line);
	}

	[Fact]
	public void Manual_tax_requires_explicit_treatment_and_a_paid_line_cannot_be_replaced_by_a_copy()
	{
		var line = new PayslipCorrectionLineDto { Name = "Income Tax", Amount = 125m, Reason = "Manual verification" };
		Rejects([], HRErrorCodes.SalaryTdsReviewRequired, line);
		line.IsManualSalaryTds = true;
		line.Name = "Withheld";
		var original = Edit([], line);
		original[0].SourceType.ShouldBe("MANUAL_SALARY_TDS");
		original[0].IsIncomeTax.ShouldBeTrue();
		Should.Throw<BusinessException>(() => PayslipCorrectionLines.EnsureAllowedAfterPayment(original, Edit([], line)))
			.Code.ShouldBe(HRErrorCodes.PayslipCorrectionPaidTds);
		line.SalaryTds = Inputs;
		Rejects([], HRErrorCodes.SalaryTdsReviewRequired, line);
	}

	[Fact]
	public void Annual_tds_inputs_never_reach_the_payslip_or_a_response()
	{
		var correction = new PayslipCorrection(Guid.NewGuid(), new PayslipDocument(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
			Guid.NewGuid(), "2026-06", 1, DateTime.UtcNow, Guid.NewGuid(), "{}", [1]), Guid.NewGuid(), "Correct TDS", Guid.NewGuid(), "{}");
		var lines = Edit([], new PayslipCorrectionLineDto { Name = "TDS", Amount = 10000m, Reason = "Salary income", SalaryTds = Inputs });
		correction.InitializeAdjustments(JsonSerializer.Serialize(lines));
		PayslipCorrectionLines.Read(correction).ShouldBe(lines);
		JsonSerializer.Serialize(correction).ShouldNotContain("1675000");
		JsonSerializer.Serialize(PayslipCorrectionLines.ToDtos(lines, correction)).ShouldNotContain("1675000");
		JsonSerializer.Serialize(PayslipCorrectionLines.ToAdjustments(lines, correction)).ShouldNotContain("1675000");
	}

	[Fact]
	public void System_lines_stay_and_cannot_be_edited()
	{
		var system = new PayslipCorrectionLine(Guid.NewGuid(), "Leave encashment", 900m, true, "Year end")
		{ SourceType = "leave_year_end_encashment", SourceId = Guid.NewGuid(), IsSystemGenerated = true };
		Edit([system]).ShouldHaveSingleItem().ShouldBe(system);
		Rejects([system], HRErrorCodes.PayrollAdjustmentSystemGeneratedReadOnly,
			new PayslipCorrectionLineDto { Id = system.Id, Name = system.Name, Amount = 1m, IsEarning = true, Reason = "Change" });
	}

	[Fact]
	public void Late_arrival_deduction_follows_corrected_attendance_after_payment()
	{
		var late = new PayslipCorrectionLine(Guid.NewGuid(), "Late arrival", 100m, false, "Late")
		{ SourceType = PayrollAdjustmentSourceTypes.LateArrivalSalaryDeduction, IsSystemGenerated = true };
		Should.NotThrow(() => PayslipCorrectionLines.EnsureAllowedAfterPayment([late], [late with { Amount = 300m }]));
	}

	[Theory]
	[InlineData("TDS", true)]
	[InlineData("TDS (2026-11 correction)", true)]
	[InlineData("Income Tax (2026-04 correction)", true)]
	[InlineData("Damage recovery (2026-11 correction)", false)]
	[InlineData("TDS correction", false)]
	public void Yearly_tds_includes_tax_settled_in_a_later_payroll(string name, bool expected) =>
		SalaryTdsCalculator.IsWithheldIncomeTax(name).ShouldBe(expected);

	private static List<PayslipCorrectionLine> Edit(IReadOnlyCollection<PayslipCorrectionLine> current, params PayslipCorrectionLineDto[] edits) =>
		PayslipCorrectionLines.Edit(current, edits, "2026-06", new DateTime(2026, 6, 30), Actor, Guid.NewGuid, Policy);

	private static void Rejects(IReadOnlyCollection<PayslipCorrectionLine> current, string code, params PayslipCorrectionLineDto[] edits) =>
		Should.Throw<BusinessException>(() => Edit(current, edits)).Code.ShouldBe(code);
}
