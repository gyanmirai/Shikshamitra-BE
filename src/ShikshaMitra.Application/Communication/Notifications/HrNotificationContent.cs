using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;

namespace ShikshaMitra.Communication.Notifications;

internal sealed record HrNotificationText(string Subject, string Message);

/// <summary>Built-in HR wording. Pay amounts, leave reasons and appraisal outcomes never appear here.</summary>
internal static class HrNotificationContent
{
	// Show the built-in copy without looking up a school template, a person or a real source link.
	internal static HrNotificationText Sample(string eventKey)
	{
		var text = Find(eventKey) ?? throw new System.ArgumentOutOfRangeException(nameof(eventKey));
		return text with { Message = text.Message
			.Replace("{{staff_name}}", "Alex Patel", System.StringComparison.Ordinal)
			.Replace("{{leave_dates}}", "12 to 14 July", System.StringComparison.Ordinal)
			.Replace("{{leave_start}}", "12 July", System.StringComparison.Ordinal)
			.Replace("{{payroll_month}}", "July 2026", System.StringComparison.Ordinal) };
	}

	internal static HrNotificationText? Find(string eventKey) => eventKey switch
	{
		LeaveSubmitted => new("Leave request to review",
			"{{staff_name}} requested leave for {{leave_dates}}. The request is waiting for a decision."),
		LeavePendingReminder => new("Leave request still waiting",
			"{{staff_name}}'s leave request for {{leave_dates}} is still waiting for a decision."),
		LeaveApproved => new("Leave approved", "Your leave for {{leave_dates}} was approved."),
		LeaveRejected => new("Leave not approved", "Your leave request for {{leave_dates}} was not approved."),
		LeaveCancelled => new("Leave cancelled", "Your leave for {{leave_dates}} was cancelled."),
		LeaveCreditReviewRequested => new("Leave credit to review",
			"A leave credit for {{staff_name}} is waiting for review. The leave started on {{leave_start}}."),
		LeaveCreditApproved => new("Leave credit approved",
			"The credit for your leave that started on {{leave_start}} was approved."),
		LeaveCreditDeclined => new("Leave credit declined",
			"The credit for your leave that started on {{leave_start}} was declined."),
		PayrollApprovalRequested => new("Payroll review requested", "The {{payroll_month}} payroll is ready for your review."),
		PayrollApproved => new("Payroll approved", "The {{payroll_month}} payroll you submitted was approved."),
		PayrollReturned => new("Payroll returned", "The {{payroll_month}} payroll you submitted was returned for changes."),
		PayslipIssued => new("Payslip available", "Your payslip for {{payroll_month}} is available."),
		PayslipCorrected => new("Corrected payslip available", "A corrected payslip for {{payroll_month}} is available."),
		PayslipCorrectionApprovalRequested => new("Payslip correction to approve",
			"A payslip correction for {{staff_name}} for {{payroll_month}} is waiting for your approval."),
		ExitCorrectionRequested => new("Exit correction to review",
			"An exit correction for {{staff_name}} is waiting for a decision."),
		ExitCorrectionDecided => new("Exit correction decided",
			"The exit correction you requested for {{staff_name}} now has a decision."),
		OnboardingSubmitted => new("Staff application received",
			"{{staff_name}} submitted a staff application. It is ready for review."),
		AppraisalPublished => new("Appraisal published", "Your appraisal has been published. Open it to read the result."),
		_ => null
	};
}
