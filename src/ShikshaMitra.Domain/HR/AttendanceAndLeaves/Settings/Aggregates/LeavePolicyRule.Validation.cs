using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public partial class LeavePolicyRule
{
	private void SetPayrollCategory(string category)
	{
		if (category is not ("PAID" or "CL" or "UNPAID")) throw new BusinessException("HR:Leave:PayrollCategoryInvalid");
		PayrollCategory = PaidType == LeavePaidType.Unpaid ? "UNPAID" : category == "CL" ? "CL" : "PAID";
	}

	private void SetEntitlement(
		LeaveEntitlementMode entitlementMode,
		int? leaveCount,
		bool allowNegativeBalance)
	{
		if (PaidType == LeavePaidType.Paid && entitlementMode == LeaveEntitlementMode.Unlimited)
		{
			throw new BusinessException(HRErrorCodes.LeaveEntitlementRequired)
				.WithData("message", "Paid leave must have a limited entitlement.");
		}

		if (PaidType == LeavePaidType.Unpaid && entitlementMode == LeaveEntitlementMode.Unlimited)
		{
			EntitlementMode = entitlementMode;
			LeaveCount = null;
			return;
		}

		if (!leaveCount.HasValue)
		{
			throw new BusinessException(HRErrorCodes.LeaveEntitlementRequired);
		}

		if (!allowNegativeBalance &&
		    (leaveCount.Value < LeavePolicyConsts.MinLeaveCount || leaveCount.Value > LeavePolicyConsts.MaxLeaveCount))
		{
			throw new BusinessException(HRErrorCodes.LeaveInvalidCount)
				.WithData("message", $"Leave count must be between {LeavePolicyConsts.MinLeaveCount} and {LeavePolicyConsts.MaxLeaveCount}");
		}

		if (allowNegativeBalance && leaveCount.Value < 0)
		{
			throw new BusinessException(HRErrorCodes.LeaveInvalidCount);
		}

		EntitlementMode = LeaveEntitlementMode.Limited;
		LeaveCount = leaveCount.Value;
	}

	private void SetCarryForward(bool carryForward, int? carryForwardLimit)
	{
		if (PaidType == LeavePaidType.Unpaid && (carryForward || carryForwardLimit.HasValue))
		{
			throw new BusinessException(HRErrorCodes.LeaveUnpaidPaidOnlyControlsNotAllowed);
		}

		if (carryForwardLimit.HasValue && carryForwardLimit.Value < 0)
		{
			throw new BusinessException(HRErrorCodes.LeaveInvalidCount);
		}

		CarryForward = carryForward;
		CarryForwardLimit = carryForward ? carryForwardLimit : null;
	}

	private void SetEncashment(bool encashable, LeaveEncashmentTiming? encashmentTiming)
	{
		if (PaidType == LeavePaidType.Unpaid && (encashable || encashmentTiming.HasValue))
		{
			throw new BusinessException(HRErrorCodes.LeaveUnpaidPaidOnlyControlsNotAllowed);
		}

		if (encashable && !encashmentTiming.HasValue)
		{
			throw new BusinessException(HRErrorCodes.LeaveEncashmentTimingRequired);
		}

		Encashable = encashable;
		EncashmentTiming = encashable ? encashmentTiming : null;
	}

	private void SetRequestRules(
		int minNoticeDays,
		int maxDaysPerRequest,
		bool allowHalfDay,
		int? attachmentRequiredAfterDays)
	{
		if (minNoticeDays < 0 || maxDaysPerRequest <= 0 || attachmentRequiredAfterDays < 0)
		{
			throw new BusinessException(HRErrorCodes.LeaveInvalidCount);
		}

		MinNoticeDays = minNoticeDays;
		MaxDaysPerRequest = maxDaysPerRequest;
		AllowHalfDay = allowHalfDay;
		AttachmentRequiredAfterDays = attachmentRequiredAfterDays;
	}
}
