using System;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class PfWagePeriod_Tests
{
	[Fact]
	public void Disabled_mandatory_membership_blocks_payroll_even_with_a_saved_profile()
	{
		var decision = PfEligibilityCalculator.Calculate(30000m, 15000m, true,
			new() { Membership = "NOT_MEMBER" }, false, false, new DateTime(2026, 10, 1));
		decision.EnrollmentRequired.ShouldBeTrue();
		RunPayroll.PayrollLockPreconditionGuard.IsBlockingLockIssue(decision.IssueCode!).ShouldBeTrue();
	}

	[Theory]
	[InlineData(8, "VOLUNTARY", 15000)]
	[InlineData(9, "MANDATORY", 25000)]
	[InlineData(10, "MANDATORY", 25000)]
	public void Enrollment_uses_month_and_uncapped_wages(int month, string status, int limit)
	{
		var decision = PfEligibilityCalculator.Calculate(40000m, 12000m, true,
			new() { Membership = "NOT_MEMBER" }, false, false, payrollMonth: new DateTime(2026, month, 1));
		decision.CoverageCeiling.ShouldBe((decimal)limit);
		decision.Wages.ShouldBe(20000m);
		decision.Status.ShouldBe(status);
	}

	[Theory]
	[InlineData(8, false, 25000, 15000, 1800)]
	[InlineData(9, false, 25000, 17333.33, 2080)]
	[InlineData(9, false, null, 20000, 2400)]
	[InlineData(9, true, 25000, 9333.33, 1120)]
	[InlineData(10, false, 25000, 20000, 2400)]
	public void Wage_periods_match_transition_examples(int month, bool newlyCovered, int? cap, decimal wages, int contribution)
	{
		var period = new PfWagePeriod(new DateTime(2026, month, 1), newlyCovered);
		var actual = period.Contribution(40000m, 12000m, cap);
		actual.ShouldBe(wages);
		Math.Round(actual * .12m, 0, MidpointRounding.AwayFromZero).ShouldBe((decimal)contribution);
	}
}
