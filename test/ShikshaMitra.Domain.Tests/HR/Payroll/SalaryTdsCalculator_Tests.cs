using ShikshaMitra.HR.Payroll.Statutory;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class SalaryTdsCalculator_Tests
{
	[Theory]
	[InlineData(1275000, 0)]
	[InlineData(1276000, 1040)]
	[InlineData(1675000, 124800)]
	[InlineData(2075000, 208000)]
	[InlineData(2475000, 312000)]
	[InlineData(2575000, 343200)]
	[InlineData(5075000, 1123200)]
	public void Annual_tax_includes_rebate_relief_and_cess(decimal annual, decimal tax)
	{
		var result = SalaryTdsCalculator.Calculate(2027, 3, annual, 0m);
		result.AnnualTax.ShouldBe(tax);
		result.MonthlyTax.ShouldBe(tax);
	}

	[Fact]
	public void Monthly_recalculation_reconciles_the_last_payment()
	{
		decimal paid = 0;
		for (var i = 0; i < 12; i++)
		{
			var result = SalaryTdsCalculator.Calculate(i < 9 ? 2026 : 2027, (3 + i) % 12 + 1, 1276000m, paid);
			result.RemainingMonths.ShouldBe(12 - i);
			paid += result.MonthlyTax;
		}
		paid.ShouldBe(1040m);
	}

	[Theory]
	[InlineData(2026, 3, 1600000, 0)]
	[InlineData(2027, 4, 1600000, 0)]
	[InlineData(2026, 6, 5075001, 0)]
	[InlineData(2026, 6, 1000000, 1)]
	[InlineData(2026, 6, 1600000, -1)]
	public void Exceptions_require_manual_review(int year, int month, decimal annual, decimal prior)
	{
		Should.Throw<BusinessException>(() => SalaryTdsCalculator.Calculate(year, month, annual, prior))
			.Code.ShouldBe(HRErrorCodes.SalaryTdsReviewRequired);
	}
}
