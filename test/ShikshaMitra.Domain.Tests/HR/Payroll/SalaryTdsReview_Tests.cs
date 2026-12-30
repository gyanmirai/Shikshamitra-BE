using System;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Statutory;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class SalaryTdsReview_Tests
{
	[Theory]
	// April, full year ahead.
	[InlineData(4, 0, 100000, 100000, false, 1200000)]
	// November after seven issued months, with unpaid leave this month.
	[InlineData(11, 700000, 60000, 100000, false, 1160000)]
	// January and March belong to the same tax year.
	[InlineData(1, 900000, 100000, 100000, false, 1200000)]
	[InlineData(3, 1100000, 100000, 100000, false, 1200000)]
	// Joined in October, so only six months count.
	[InlineData(10, 0, 200000, 200000, false, 1200000)]
	// Leaving this month, so nothing is projected.
	[InlineData(8, 400000, 50000, 100000, true, 450000)]
	public void Estimate_adds_issued_current_and_projected_salary(int month, decimal issued, decimal current,
		decimal full, bool leaving, decimal expected) =>
		SalaryTdsReview.EstimateAnnualSalary(month, issued, current, full, leaving).ShouldBe(expected);

	[Theory]
	[InlineData(1275000, 0, null)]
	[InlineData(1276000, 0, IssueCodes.TdsReviewRequired)]
	[InlineData(1276000, 1040, null)]
	[InlineData(1675000, 124799, IssueCodes.TdsReviewRequired)]
	[InlineData(1675000, 200000, null)]
	[InlineData(5075000, 1123200, null)]
	[InlineData(5075001, 9999999, IssueCodes.TdsReviewRequired)]
	[InlineData(0, 0, null)]
	public void Review_is_required_only_when_tax_remains(decimal annual, decimal withheld, string? issue) =>
		SalaryTdsReview.FindIssue(SalaryTdsCalculator_Tests.Policy, 2027, 3, annual, withheld).ShouldBe(issue);

	[Theory]
	[InlineData(2026, 3)]
	[InlineData(2027, 4)]
	public void Uncovered_tax_years_require_review_for_paid_rows_even_when_withholding_is_high(int year, int month)
	{
		SalaryTdsReview.FindIssue(SalaryTdsCalculator_Tests.Policy, year, month, 3000000m, 0m).ShouldBe(IssueCodes.TdsRulesUnavailable);
		SalaryTdsReview.FindIssue(SalaryTdsCalculator_Tests.Policy, year, month, 100m, 1000m).ShouldBe(IssueCodes.TdsRulesUnavailable);
		SalaryTdsReview.FindIssue(SalaryTdsCalculator_Tests.Policy, year, month, 0m, 0m).ShouldBeNull();
		PayrollLockPreconditionGuard.IsBlockingLockIssue(IssueCodes.TdsRulesUnavailable).ShouldBeTrue();
		PayrollLockPreconditionGuard.IsBlockingLockIssue(IssueCodes.TdsReviewRequired).ShouldBeTrue();
	}

	[Theory]
	[InlineData(2026, 4, 2026)]
	[InlineData(2026, 12, 2026)]
	[InlineData(2027, 3, 2026)]
	[InlineData(2027, 4, 2027)]
	public void Tax_year_starts_in_april(int year, int month, int expected) => SalaryTdsReview.TaxYear(year, month).ShouldBe(expected);

	[Fact]
	public void Decision_needs_a_reason_and_reopens_when_salary_rises()
	{
		SalaryTdsDecision Create(string reason) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 2026, "2026-06", 1500000m, reason);
		Should.Throw<BusinessException>(() => Create(" "));
		Should.Throw<BusinessException>(() => Create(new string('x', 513)));
		var decision = Create(" Certificate checked ");
		decision.Reason.ShouldBe("Certificate checked");
		decision.Covers(1500000m).ShouldBeTrue();
		decision.Covers(1400000m).ShouldBeTrue();
		decision.Covers(1500001m).ShouldBeFalse();
		decision.Record("2026-07", 1600000m, "Rechecked");
		decision.RecordedMonth.ShouldBe("2026-07");
		decision.Covers(1600000m).ShouldBeTrue();
	}
}
