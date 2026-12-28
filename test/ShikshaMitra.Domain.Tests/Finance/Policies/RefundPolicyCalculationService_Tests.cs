using System;
using System.Collections.Generic;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Domain.Finance.Policies;

public class RefundPolicyCalculationService_Tests
{
	private readonly RefundPolicyCalculationService _service = new();

	[Theory]
	[InlineData(5000, 0, 0)]
	[InlineData(2000, 1000, 2000)]
	public void Percentage_Entitlement_Is_Based_On_Original_Payment(int processed, int reserved, int expected)
	{
		var result = _service.Calculate(BuildPolicy(RefundAmountMode.Percentage, percentageValue: 50m),
			new RefundPolicyCalculationInput(10000m, processed, reserved, processed + reserved, null));
		Assert.Equal(expected, result.FinalRefund);
	}

	[Theory]
	[InlineData(1000, 0)]
	[InlineData(400, 600)]
	public void Fixed_Entitlement_Is_Shared_Across_Student_Year_Payments(int committed, int expected)
	{
		var result = _service.Calculate(BuildPolicy(RefundAmountMode.FixedAmount, fixedAmount: 1000m),
			new RefundPolicyCalculationInput(10000m, 0m, 0m, committed, null));
		Assert.Equal(expected, result.FinalRefund);
	}

	[Theory]
	[InlineData(10000, 5000, 0)]
	[InlineData(10000, 3000, 2000)]
	[InlineData(3, 0, 1)]
	[InlineData(3, 1, 0)]
	public void Percentage_Allocation_Has_An_Immutable_Hard_Ceiling(int paid, int committed, int expected)
	{
		var policy = BuildPolicy(RefundAmountMode.Percentage, percentageValue: 50m);
		Assert.Equal(expected, RefundPolicyCalculationService.GetAllocationRemaining(policy, paid, committed));
	}

	[Fact]
	public void Historic_Fractional_Commitment_Cannot_Round_A_Refund_Past_The_Entitlement()
	{
		var result = _service.Calculate(BuildPolicy(RefundAmountMode.Percentage, percentageValue: 50m),
			new RefundPolicyCalculationInput(100m, 49.5m, 0m, 49.5m, null));
		Assert.Equal(0m, result.FinalRefund);
	}

	[Fact]
	public void Percentage_Simulation_Respects_The_Unrounded_Hard_Entitlement()
	{
		var result = _service.Calculate(BuildPolicy(RefundAmountMode.Percentage, percentageValue: 50m),
			new RefundPolicyCalculationInput(3m, 0m, 0m, 0m, null));
		Assert.Equal(1m, result.FinalRefund);
	}

	[Fact]
	public void Percentage_Allocation_Deduction_Is_Stable_When_Combined_With_Other_Payments()
	{
		var policy = BuildPolicy(RefundAmountMode.Percentage, percentageValue: 50m,
			deductionType: RefundDeductionType.Percentage, deductionValue: 10m);
		Assert.Equal(4500m, RefundPolicyCalculationService.GetAllocationRemaining(policy, 10000m, 0m));
		Assert.Equal(0m, RefundPolicyCalculationService.GetAllocationRemaining(policy, 10000m, 4500m));
	}

	[Fact]
	public void Remaining_Paid_Amount_Subtracts_Processed_Refunds_And_Reservations()
	{
		var result = _service.Calculate(
			BuildPolicy(RefundAmountMode.RemainingPaidAmount),
			new RefundPolicyCalculationInput(1000m, 150m, 100m, 250m, null));

		Assert.Equal(750m, result.RemainingEligible);
		Assert.Equal(750m, result.FinalRefund);
	}

	[Fact]
	public void Percentage_Deduction_And_Both_Caps_Are_Applied_In_Order()
	{
		var policy = BuildPolicy(
			RefundAmountMode.Percentage,
			percentageValue: 80m,
			maximumPerRequest: 600m,
			maximumPerStudentYear: 700m,
			deductionType: RefundDeductionType.Percentage,
			deductionValue: 10m);

		var result = _service.Calculate(
			policy,
			new RefundPolicyCalculationInput(1000m, 0m, 0m, 250m, null));

		Assert.Equal(800m, result.RawRefund);
		Assert.Equal(80m, result.DeductionAmount);
		Assert.Equal(450m, result.FinalRefund);
		Assert.Equal(270m, result.CapAdjustment);
	}

	[Fact]
	public void Refund_Never_Exceeds_Remaining_Settled_Money()
	{
		var result = _service.Calculate(
			BuildPolicy(RefundAmountMode.FixedAmount, fixedAmount: 5000m),
			new RefundPolicyCalculationInput(500m, 100m, 50m, 0m, null));

		Assert.Equal(350m, result.FinalRefund);
	}

	[Fact]
	public void Round_Up_Never_Exceeds_A_Fractional_Eligible_Balance()
	{
		var policy = BuildPolicy(
			RefundAmountMode.RemainingPaidAmount,
			roundingMethod: RoundingMethodType.RoundUp);

		var result = _service.Calculate(
			policy,
			new RefundPolicyCalculationInput(100m, 99.60m, 0m, 0m, null));

		Assert.Equal(0.40m, result.RemainingEligible);
		Assert.Equal(0m, result.FinalRefund);
	}

	[Fact]
	public void Manual_Mode_Requires_A_Positive_Requested_Amount()
	{
		var exception = Assert.Throws<BusinessException>(() => _service.Calculate(
			BuildPolicy(RefundAmountMode.ManualUpToEligible),
			new RefundPolicyCalculationInput(500m, 0m, 0m, 0m, null)));

		Assert.Equal(RefundPolicyErrorCodes.InputNotAllowed, exception.Code);
	}

	[Theory]
	[InlineData(RefundAmountMode.RemainingPaidAmount, 200)]
	[InlineData(RefundAmountMode.FixedAmount, 200)]
	[InlineData(RefundAmountMode.Percentage, 100)]
	public void Requested_Amount_Is_A_Ceiling_Within_The_Policy_Formula(RefundAmountMode mode, int expected)
	{
		var result = _service.Calculate(BuildPolicy(mode, fixedAmount: 500m, percentageValue: 10m),
			new RefundPolicyCalculationInput(1000m, 0m, 0m, 0m, 200m));
		Assert.Equal(expected, result.FinalRefund);
	}

	[Fact]
	public void Manual_Zero_Request_Retains_The_Input_Not_Allowed_Error()
	{
		var error = Assert.Throws<BusinessException>(() => _service.Calculate(
			BuildPolicy(RefundAmountMode.ManualUpToEligible), new RefundPolicyCalculationInput(100m, 0m, 0m, 0m, 0m)));
		Assert.Equal(RefundPolicyErrorCodes.InputNotAllowed, error.Code);
	}

	[Theory]
	[InlineData(200, 200)]
	[InlineData(900, 450)]
	public void Requested_Ceiling_Preserves_The_Formula_Deduction_And_Year_Cap(int requested, int expected)
	{
		var policy = BuildPolicy(RefundAmountMode.Percentage, percentageValue: 80m,
			maximumPerRequest: 600m, maximumPerStudentYear: 700m,
			deductionType: RefundDeductionType.Percentage, deductionValue: 10m);
		var result = _service.Calculate(policy, new RefundPolicyCalculationInput(1000m, 0m, 0m, 250m, requested));
		Assert.Equal(800m, result.RawRefund);
		Assert.Equal(80m, result.DeductionAmount);
		Assert.Equal(expected, result.FinalRefund);
	}

	[Fact]
	public void Unarchive_Returns_An_Archived_Policy_To_Draft()
	{
		var policy = new RefundPolicy(
			Guid.NewGuid(),
			Guid.NewGuid(),
			Guid.NewGuid(),
			BuildUpdateModel());

		policy.Archive();
		policy.Unarchive();

		Assert.Equal(RefundPolicyStatus.Draft, policy.Status);
		Assert.Equal(3, policy.Version);
	}

	[Fact]
	public void Legacy_Partial_Flag_Does_Not_Reject_Manual_Policy_Calculations()
	{
		var policy = new RefundPolicy(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
			BuildUpdateModel() with { AmountMode = RefundAmountMode.ManualUpToEligible, AllowPartialRefund = false });
		var result = _service.Calculate(policy.ToSnapshot(), new RefundPolicyCalculationInput(1000m, 0m, 0m, 0m, 200m));
		Assert.Equal(200m, result.FinalRefund);
	}

	private static RefundPolicySnapshot BuildPolicy(
		RefundAmountMode amountMode,
		decimal? percentageValue = null,
		decimal? fixedAmount = null,
		decimal? maximumPerRequest = null,
		decimal? maximumPerStudentYear = null,
		RefundDeductionType deductionType = RefundDeductionType.None,
		decimal? deductionValue = null,
		RoundingMethodType roundingMethod = RoundingMethodType.None) => new(
		Guid.NewGuid(),
		Guid.NewGuid(),
		"Test refund policy",
		"REF-TEST",
		RefundPolicyStatus.Active,
		false,
		RefundFeeHeadScope.AllFeeHeads,
		[],
		false,
		false,
		true,
		amountMode,
		percentageValue,
		fixedAmount,
		maximumPerRequest,
		maximumPerStudentYear,
		roundingMethod,
		deductionType,
		deductionValue,
		null,
		deductionType == RefundDeductionType.None ? string.Empty : "Administrative deduction",
		[RefundPayoutMethod.BankTransfer],
		7,
		1);

	private static RefundPolicyUpdateModel BuildUpdateModel() => new(
		"Test refund policy",
		"REF-TEST",
		null,
		RefundPolicyStatus.Draft,
		false,
		RefundFeeHeadScope.AllFeeHeads,
		Array.Empty<Guid>(),
		false,
		false,
		true,
		RefundAmountMode.RemainingPaidAmount,
		null,
		null,
		null,
		null,
		RoundingMethodType.None,
		RefundDeductionType.None,
		null,
		null,
		null,
		new List<RefundPayoutMethod> { RefundPayoutMethod.BankTransfer },
		7);
}
