namespace ShikshaMitra.Communication.Notifications;

public static class HrNotificationEventKeys
{
	public const string LeaveSubmitted = "HR.Leave.Submitted";
	public const string LeaveApproved = "HR.Leave.Approved";
	public const string LeaveRejected = "HR.Leave.Rejected";
	public const string LeaveCancelled = "HR.Leave.Cancelled";
	public const string LeavePendingReminder = "HR.Leave.PendingReminder";
	public const string LeaveCreditReviewRequested = "HR.LeaveCredit.ReviewRequested";
	public const string LeaveCreditApproved = "HR.LeaveCredit.Approved";
	public const string LeaveCreditDeclined = "HR.LeaveCredit.Declined";
	public const string PayrollApprovalRequested = "HR.Payroll.ApprovalRequested";
	public const string PayrollApproved = "HR.Payroll.Approved";
	public const string PayrollReturned = "HR.Payroll.Returned";
	public const string PayslipIssued = "HR.Payslip.Issued";
	public const string PayslipCorrected = "HR.Payslip.Corrected";
	public const string PayslipCorrectionApprovalRequested = "HR.PayslipCorrection.ApprovalRequested";
	public const string ExitCorrectionRequested = "HR.ExitCorrection.Requested";
	public const string ExitCorrectionDecided = "HR.ExitCorrection.Decided";
	public const string OnboardingSubmitted = "HR.Onboarding.Submitted";
	public const string AppraisalPublished = "HR.Appraisal.Published";

	public const string LeaveSource = "HR.Leave";
	public const string LeaveReminderSource = "HR.LeaveReminder";
	public const string LeaveCreditSource = "HR.LeaveCredit";
	public const string PayrollSource = "HR.PayrollSubmission";
	public const string PayslipSource = "HR.Payslip";
	public const string PayslipCorrectionSource = "HR.PayslipCorrection";
	public const string ExitCorrectionSource = "HR.ExitCorrection";
	public const string OnboardingSource = "HR.OnboardingApplication";
	public const string AppraisalSource = "HR.Appraisal";

	public const string Employee = "Employee";
	public const string LeaveApprover = "LeaveApprover";
	public const string PayrollApprover = "PayrollApprover";
	public const string PayrollSubmitter = "PayrollSubmitter";
	public const string ExitCorrectionApprover = "ExitCorrectionApprover";
	public const string ExitCorrectionRequester = "ExitCorrectionRequester";
	public const string OnboardingStaff = "OnboardingStaff";

	public static string? SourceFor(string? key) => key switch
	{
		LeaveSubmitted or LeaveApproved or LeaveRejected or LeaveCancelled => LeaveSource,
		LeavePendingReminder => LeaveReminderSource,
		LeaveCreditReviewRequested or LeaveCreditApproved or LeaveCreditDeclined => LeaveCreditSource,
		PayrollApprovalRequested or PayrollApproved or PayrollReturned => PayrollSource,
		PayslipIssued or PayslipCorrected => PayslipSource,
		PayslipCorrectionApprovalRequested => PayslipCorrectionSource,
		ExitCorrectionRequested or ExitCorrectionDecided => ExitCorrectionSource,
		OnboardingSubmitted => OnboardingSource,
		AppraisalPublished => AppraisalSource,
		_ => null
	};

	public static string? SelectorFor(string? key) => key switch
	{
		LeaveSubmitted or LeavePendingReminder or LeaveCreditReviewRequested => LeaveApprover,
		PayrollApprovalRequested or PayslipCorrectionApprovalRequested => PayrollApprover,
		PayrollApproved or PayrollReturned => PayrollSubmitter,
		ExitCorrectionRequested => ExitCorrectionApprover,
		ExitCorrectionDecided => ExitCorrectionRequester,
		OnboardingSubmitted => OnboardingStaff,
		LeaveApproved or LeaveRejected or LeaveCancelled or LeaveCreditApproved or LeaveCreditDeclined or
			PayslipIssued or PayslipCorrected or AppraisalPublished => Employee,
		_ => null
	};

	public static bool Contains(string? key) => SourceFor(key) != null;

	public static bool IsSource(string? source) => source is LeaveSource or LeaveReminderSource or LeaveCreditSource or
		PayrollSource or PayslipSource or PayslipCorrectionSource or ExitCorrectionSource or OnboardingSource or AppraisalSource;

	// Payslip delivery already sends its own email, so these events stay inside the app.
	public static bool SupportsEmail(string? key) => Contains(key) && key is not (PayslipIssued or PayslipCorrected);
}
