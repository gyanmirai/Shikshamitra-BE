namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public sealed record LeavePolicyRuleInput(
	LeavePaidType PaidType,
	LeaveEntitlementMode EntitlementMode,
	LeaveAccrualPolicyType AccrualPolicyType,
	int? LeaveCount,
	bool CarryForward,
	int? CarryForwardLimit,
	bool Encashable,
	LeaveEncashmentTiming? EncashmentTiming,
	bool RequiresApproval,
	int MinNoticeDays,
	int MaxDaysPerRequest,
	bool AllowHalfDay,
	int? AttachmentRequiredAfterDays,
	bool AllowNegativeBalance,
	bool IsActive, string PayrollCategory = "PAID");
