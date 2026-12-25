using System;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.Domain.Finance.Policies;

public class RefundPolicyCalculationService : DomainService
{
	public RefundPolicyCalculationResult Calculate(RefundPolicySnapshot policy, RefundPolicyCalculationInput input)
	{
		if (input.SettledPaidAmount < 0 || input.PriorProcessedRefund < 0 ||
			input.ActiveReservation < 0 || input.StudentYearRefundedOrReserved < 0)
			throw new BusinessException(RefundPolicyErrorCodes.InvalidSimulationInput);

		var remainingEligible = Math.Max(0m,
			input.SettledPaidAmount - input.PriorProcessedRefund - input.ActiveReservation);
		var committed = input.PriorProcessedRefund + input.ActiveReservation;
		decimal rawRefund = policy.AmountMode switch
		{
			RefundAmountMode.RemainingPaidAmount => remainingEligible,
			RefundAmountMode.ManualUpToEligible when input.RequestedAmount is > 0 => input.RequestedAmount.Value,
			RefundAmountMode.ManualUpToEligible => throw new BusinessException(RefundPolicyErrorCodes.InputNotAllowed),
			RefundAmountMode.FixedAmount => policy.FixedAmount ?? 0m,
			RefundAmountMode.Percentage => input.SettledPaidAmount * (policy.PercentageValue ?? 0m) / 100m,
			_ => 0m
		};

		var cumulative = policy.AmountMode is RefundAmountMode.FixedAmount or RefundAmountMode.Percentage;
		var boundedRaw = policy.AmountMode == RefundAmountMode.FixedAmount ? rawRefund
			: Math.Min(rawRefund, cumulative ? input.SettledPaidAmount : remainingEligible);
		var deduction = CalculateDeduction(policy, boundedRaw);

		var afterDeduction = Math.Max(0m, boundedRaw - deduction);
		if (cumulative)
		{
			var entitlement = decimal.Floor(afterDeduction);
			var consumed = policy.AmountMode == RefundAmountMode.FixedAmount
				? Math.Max(committed, input.StudentYearRefundedOrReserved)
				: committed;
			afterDeduction = Math.Max(0m, entitlement - consumed);
		}
		var requestCap = policy.MaximumPerRequest ?? decimal.MaxValue;
		var studentYearCap = policy.MaximumPerStudentYear.HasValue
			? Math.Max(0m, policy.MaximumPerStudentYear.Value - input.StudentYearRefundedOrReserved)
			: decimal.MaxValue;
		var hardCeiling = Math.Min(remainingEligible,
			Math.Min(input.RequestedAmount ?? decimal.MaxValue, Math.Min(requestCap, studentYearCap)));
		if (cumulative) hardCeiling = Math.Min(hardCeiling, afterDeduction);
		var capped = Math.Min(afterDeduction, hardCeiling);
		var finalRefund = ShikshaMitra.Finance.WholeRupeeAmounts.RoundUpWithin(capped, hardCeiling);

		return new RefundPolicyCalculationResult(
			input.SettledPaidAmount,
			input.PriorProcessedRefund,
			input.ActiveReservation,
			remainingEligible,
			rawRefund,
			deduction,
			Math.Max(0m, afterDeduction - capped),
			finalRefund);
	}

	// A percentage belongs to the immutable payment allocation. A combined request
	// cannot borrow the entitlement of one allocation to over-refund another.
	public static decimal GetAllocationRemaining(RefundPolicySnapshot policy, decimal paid, decimal committed)
	{
		var ceiling = paid;
		if (policy.AmountMode == RefundAmountMode.Percentage)
		{
			var grossEntitlement = Math.Min(paid, paid * (policy.PercentageValue ?? 0m) / 100m);
			ceiling = decimal.Floor(grossEntitlement - CalculateDeduction(policy, grossEntitlement));
		}
		return Math.Max(0m, ceiling - committed);
	}

	private static decimal CalculateDeduction(RefundPolicySnapshot policy, decimal amount)
	{
		var deduction = policy.DeductionType switch
		{
			RefundDeductionType.FixedAmount => policy.DeductionValue ?? 0m,
			RefundDeductionType.Percentage => amount * (policy.DeductionValue ?? 0m) / 100m,
			_ => 0m
		};
		if (policy.MaximumDeduction.HasValue)
			deduction = Math.Min(deduction, policy.MaximumDeduction.Value);
		return Math.Min(deduction, amount);
	}

	private static decimal ApplyRounding(decimal value, RoundingMethodType method) =>
		ShikshaMitra.Finance.WholeRupeeAmounts.RoundUp(value);
}

public sealed record RefundPolicyCalculationInput(
	decimal SettledPaidAmount,
	decimal PriorProcessedRefund,
	decimal ActiveReservation,
	decimal StudentYearRefundedOrReserved,
	decimal? RequestedAmount);

public sealed record RefundPolicyCalculationResult(
	decimal SettledPaidAmount,
	decimal PriorProcessedRefund,
	decimal ActiveReservation,
	decimal RemainingEligible,
	decimal RawRefund,
	decimal DeductionAmount,
	decimal CapAdjustment,
	decimal FinalRefund);
