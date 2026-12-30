using System;
using System.Text.RegularExpressions;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Communication.Notifications;

public sealed record NotificationDefaultTemplateContent(string Subject, string Body);

public sealed partial class NotificationDefaultTemplateFactory : ITransientDependency
{
	public NotificationDefaultTemplateContent Create(NotificationEventDefinition definition, string recipientKind,
		CommunicationChannelType channel, string language)
	{
		if (!string.Equals(language, "en", StringComparison.OrdinalIgnoreCase)) throw new BusinessException(NotificationErrorCodes.TemplateInvalid);
		if (HrNotificationContent.Find(definition.EventKey) is { } hr)
			return new(hr.Subject, channel == CommunicationChannelType.Email
				? $"<p>Hello {{{{recipient_name}}}},</p><p>{hr.Message}</p><p><a href=\"{{{{source_link}}}}\">View details</a></p><p>{{{{school_name}}}}</p>"
				: hr.Message);
		if (definition.EventKey == SchoolScheduleNotificationSource.Event)
		{
			const string scheduleSubject = "School schedule notice";
			const string scheduleBody = "{{schedule_title}}: {{schedule_action}}. Starts {{schedule_start}}.";
			return new(scheduleSubject, channel == CommunicationChannelType.Email ? $"<p>{scheduleBody}</p>" : scheduleBody);
		}
		var action = definition.EventKey.Split('.')[^1];
		var title = Words().Replace(action, "$1 $2");
		var subject = definition.EventKey switch
		{
			_ when FinanceAuditNotificationEvents.Find(definition.EventKey) is { } audit => audit.Category + " " + title.ToLowerInvariant(),
			AcademicNotificationEventKeys.SettingsOperationalImpact => "Academic settings change",
			AcademicNotificationEventKeys.SummaryWeekly => "Weekly academic summary",
			AcademicNotificationEventKeys.Student360GuardianMessage => "Academic update",
			AcademicNotificationEventKeys.Student360MeetingRequested => "Academic meeting request",
			StudentNotificationEventKeys.RegisterUnsubmitted => "Attendance register due",
			StudentNotificationEventKeys.LowAttendanceDigest => "Weekly low attendance summary",
			StudentNotificationEventKeys.AbsenceRecorded => "Attendance update",
			StudentNotificationEventKeys.AbsenceUpdated => "Attendance corrected",
			StudentNotificationEventKeys.LeaveApproved => "Leave approved",
			StudentNotificationEventKeys.LeaveRejected => "Leave rejected",
			StudentNotificationEventKeys.ParentRegistrationReadyForReview => "Registration ready for review",
			StudentNotificationEventKeys.OnboardingCaseReady => "Student setup ready",
			StudentNotificationEventKeys.OnboardingLoginDeliveryFailed => "Login email needs follow-up",
			TransportNotificationEventKeys.Submitted => "Transport request received",
			TransportNotificationEventKeys.ReviewRequested => "Transport request awaiting review",
			TransportNotificationEventKeys.OnHold => "Transport request on hold",
			TransportNotificationEventKeys.Cancelled => "Transport request cancelled",
			TransportNotificationEventKeys.CancellationSubmitted => "Transport cancellation request received",
			TransportNotificationEventKeys.CancellationReviewRequested => "Transport cancellation awaiting review",
			TransportNotificationEventKeys.CancellationApproved => "Transport cancellation approved",
			TransportNotificationEventKeys.CancellationRejected => "Transport cancellation rejected",
			TransportNotificationEventKeys.CancellationOnHold => "Transport cancellation on hold",
			TransportNotificationEventKeys.CancellationWithdrawn => "Transport cancellation request withdrawn",
			TransportNotificationEventKeys.RouteAssigned => "Student route assigned",
			TransportNotificationEventKeys.StopChanged => "Transport stop changed",
			TransportNotificationEventKeys.MembershipActivated => "Transport membership activated",
			TransportNotificationEventKeys.MembershipEnded => "Transport membership ended",
			TransportNotificationEventKeys.RouteCreated => "New transport route created",
			TransportNotificationEventKeys.RoutePublished => "Transport route published",
			TransportNotificationEventKeys.StopCreated => "New transport stop created",
			TransportNotificationEventKeys.RouteStopAdded => "Stop added to your route",
			TransportNotificationEventKeys.ConductorAssigned => "Transport route assigned to conductor",
			TransportNotificationEventKeys.StaffAdded => "Transport staff enrolled",
			TransportNotificationEventKeys.VehicleRegistered => "Transport vehicle registered",
			TransportNotificationEventKeys.ComplianceExpiring => "Vehicle compliance expires soon",
			TransportNotificationEventKeys.ComplianceExpired => "Vehicle compliance expired",
			TransportNotificationEventKeys.Boarded => "Student boarded transport",
			TransportNotificationEventKeys.DroppedOff => "Student dropped off",
			TransportNotificationEventKeys.DidNotRide => "Student did not ride",
			TransportNotificationEventKeys.AttendanceCorrected => "Transport attendance corrected",
			TransportNotificationEventKeys.FeeApplied => "Transport fee applied",
			TransportNotificationEventKeys.FeeActionRequired => "Transport fee needs review",
			TransportNotificationEventKeys.DriverAssigned => "Transport route assigned",
			TransportNotificationEventKeys.MaintenanceRecorded => "Vehicle maintenance recorded",
			TransportNotificationEventKeys.Approved => "Transport request approved",
			TransportNotificationEventKeys.Rejected => "Transport request rejected",
			FinanceNotificationEventKeys.ReceiptIssued => "Fee receipt available",
			FinanceNotificationEventKeys.PendingVerification => "Fee payment awaiting verification",
			FinanceNotificationEventKeys.VerificationRejected => "Fee payment could not be verified",
			FinanceNotificationEventKeys.DueSoon => "Upcoming fee payment",
			FinanceNotificationEventKeys.Overdue => "Overdue fee payment",
			_ => definition.Category + ": " + title
		};
		var message = (recipientKind, definition.EventKey) switch
		{
			("StudentAccount", TransportNotificationEventKeys.Submitted) => "The school has received your transport request.",
			("StudentAccount", TransportNotificationEventKeys.OnHold) => "Your transport request is on hold. Contact the transport office for details.",
			("StudentAccount", TransportNotificationEventKeys.Cancelled) => "Your transport request has been cancelled.",
			("StudentAccount", TransportNotificationEventKeys.RouteAssigned) => "You have been assigned to a transport route. Check your transport details.",
			("StudentAccount", TransportNotificationEventKeys.StopChanged) => "Your approved transport route or stop has changed. Check your updated transport details.",
			("StudentAccount", TransportNotificationEventKeys.MembershipActivated) => "Your transport membership has been activated.",
			("StudentAccount", TransportNotificationEventKeys.MembershipEnded) => "Your transport membership has ended.",
			("StudentAccount", TransportNotificationEventKeys.Boarded) => "You have been marked as boarded on the scheduled transport trip.",
			("StudentAccount", TransportNotificationEventKeys.DroppedOff) => "You have been marked as dropped off from the scheduled transport trip.",
			("StudentAccount", TransportNotificationEventKeys.DidNotRide) => "You have been marked as not riding the scheduled transport trip.",
			("StudentAccount", TransportNotificationEventKeys.AttendanceCorrected) => "Your transport attendance entry was corrected. Contact the school to confirm the updated status.",
			("StudentAccount", TransportNotificationEventKeys.Approved) => "Your transport request has been approved. Check your transport details.",
			("StudentAccount", TransportNotificationEventKeys.Rejected) => "Your transport request was rejected. Contact the school for more information.",
			(_, TransportNotificationEventKeys.Submitted) => "The school has received your child’s transport request.",
			(_, TransportNotificationEventKeys.ReviewRequested) => "A transport request has been submitted and needs review.",
			(_, TransportNotificationEventKeys.OnHold) => "Your child’s transport request is on hold. Contact the transport office for details.",
			(_, TransportNotificationEventKeys.Cancelled) => "Your child’s transport request has been cancelled.",
			(_, TransportNotificationEventKeys.CancellationSubmitted) => "The school has received the transport cancellation request. Service continues until an approved last service date.",
			(_, TransportNotificationEventKeys.CancellationReviewRequested) => "A transport cancellation request needs review.",
			(_, TransportNotificationEventKeys.CancellationApproved) => "The transport cancellation was approved. Review the last service date in the request.",
			(_, TransportNotificationEventKeys.CancellationRejected) => "The transport cancellation request was rejected. Review the request for details.",
			(_, TransportNotificationEventKeys.CancellationOnHold) => "The transport cancellation request is on hold. Review the request for details.",
			(_, TransportNotificationEventKeys.CancellationWithdrawn) => "The transport cancellation request has been withdrawn.",
			(_, TransportNotificationEventKeys.RouteAssigned) => "Your child has been assigned to a transport route. Contact the school for pickup and drop-off details.",
			(_, TransportNotificationEventKeys.StopChanged) => "Your child’s approved transport route or stop has changed. Contact the school for the updated arrangements.",
			(_, TransportNotificationEventKeys.MembershipActivated) => "Your child’s transport membership has been activated.",
			(_, TransportNotificationEventKeys.MembershipEnded) => "Your child’s transport membership has ended.",
			(_, TransportNotificationEventKeys.RouteCreated) => "A transport route has been created. Review it in Transport.",
			(_, TransportNotificationEventKeys.RoutePublished) => "A transport route and its schedules have been published.",
			(_, TransportNotificationEventKeys.StopCreated) => "A new transport stop has been created.",
			(_, TransportNotificationEventKeys.RouteStopAdded) => "A stop has been added to your assigned route. Review the updated schedule.",
			(_, TransportNotificationEventKeys.ConductorAssigned) => "You have been assigned to a transport route as its conductor.",
			(_, TransportNotificationEventKeys.StaffAdded) => "You have been enrolled in the school's transport staff. Contact the transport office for your responsibilities.",
			(_, TransportNotificationEventKeys.VehicleRegistered) => "A new transport vehicle has been registered.",
			(_, TransportNotificationEventKeys.ComplianceExpiring) => "The {{certificate_type}} certificate for vehicle {{vehicle_number}} expires on {{expiry_date}}. Review fleet compliance.",
			(_, TransportNotificationEventKeys.ComplianceExpired) => "The {{certificate_type}} certificate for vehicle {{vehicle_number}} expired on {{expiry_date}}. Review fleet compliance.",
			(_, TransportNotificationEventKeys.Boarded) => "Your child has boarded the scheduled transport trip.",
			(_, TransportNotificationEventKeys.DroppedOff) => "Your child has been marked as dropped off from the scheduled transport trip.",
			(_, TransportNotificationEventKeys.DidNotRide) => "Your child was marked as not riding the scheduled transport trip.",
			(_, TransportNotificationEventKeys.AttendanceCorrected) => "A transport attendance entry for your child was corrected. Contact the school to confirm the updated status.",
			(_, TransportNotificationEventKeys.FeeApplied) => "The approved transport fee has been added to your child’s Finance fee structure.",
			(_, TransportNotificationEventKeys.FeeActionRequired) => "A transport fee could not be applied. Review the approved request and Finance fee configuration.",
			(_, TransportNotificationEventKeys.DriverAssigned) => "You have been assigned to a transport route. Contact the transport office for your schedule.",
			(_, TransportNotificationEventKeys.MaintenanceRecorded) => "A maintenance record has been added for your assigned vehicle. Contact the transport office for details.",
			(_, TransportNotificationEventKeys.Approved) => "Your child’s transport request has been approved. Contact the school for route and pickup details.",
			(_, TransportNotificationEventKeys.Rejected) => "Your child’s transport request was rejected. Contact the school for more information.",
			(_, FinanceNotificationEventKeys.ReceiptIssued) => "A fee receipt is available. Open Finance to see the payment details.",
			(_, FinanceNotificationEventKeys.PendingVerification) => "The school recorded your fee payment and is checking it. A provisional receipt is available.",
			(_, FinanceNotificationEventKeys.VerificationRejected) => "The school could not verify your fee payment. Open Finance to check the payment status.",
			(_, FinanceNotificationEventKeys.DueSoon) => "A fee installment is due by {{fee_due_date}}. View fee details for the current balance.",
			(_, FinanceNotificationEventKeys.Overdue) => "A fee installment due on {{fee_due_date}} still has a balance. View fee details for the current balance.",
			("AssignedTeacher", AcademicNotificationEventKeys.HomeworkOverdue or AcademicNotificationEventKeys.AssignmentOverdue) =>
				"{{task_title}} had {{missing_submission_count}} missing submissions when this summary was prepared.",
			("AssignedTeacher", AcademicNotificationEventKeys.HomeworkSubmitted or AcademicNotificationEventKeys.AssignmentSubmitted) =>
				"Submissions recorded for {{task_title}} during this digest window: {{submitted_count}}.",
			(_, AcademicNotificationEventKeys.HomeworkRevisionRequested or AcademicNotificationEventKeys.AssignmentRevisionRequested) =>
				"A revision was requested for {{task_title}}.",
			("Guardian" or "StudentAccount", AcademicNotificationEventKeys.TimetablePublished) =>
				"The timetable for {{class_name}} has been published.",
			("Guardian" or "StudentAccount", AcademicNotificationEventKeys.TimetableChanged) =>
				"A timetable period for {{class_name}} has changed.",
			("Guardian" or "StudentAccount", AcademicNotificationEventKeys.TimetableWithdrawn) =>
				"The timetable for {{class_name}} has been withdrawn.",
			(_, AcademicNotificationEventKeys.TimetablePublished) => "Your teaching timetable has been published.",
			(_, AcademicNotificationEventKeys.TimetableChanged) => "A period you were assigned has changed.",
			(_, AcademicNotificationEventKeys.TimetableWithdrawn) => "A timetable containing your assigned periods has been withdrawn.",
			(_, AcademicNotificationEventKeys.TimetableDayReminder) =>
				"Your timetable for {{session_date}} has {{period_count}} scheduled periods. Period times: {{period_times}}.",
			("SubstituteTeacher", AcademicNotificationEventKeys.SubstitutionAssigned) =>
				"You have a substitute duty for {{period_name}} on {{session_date}}.",
			("PreviousSubstitute", AcademicNotificationEventKeys.SubstitutionChanged) =>
				"You are no longer assigned to the substitute duty for {{period_name}} on {{session_date}}.",
			("SubstituteTeacher", AcademicNotificationEventKeys.SubstitutionChanged) =>
				"Your substitute duty is {{period_name}} on {{session_date}}, from {{start_time}} to {{end_time}}.",
			(_, AcademicNotificationEventKeys.SubstitutionChanged) =>
				"The substitute duty is now {{period_name}} on {{session_date}}, from {{start_time}} to {{end_time}}.",
			(_, AcademicNotificationEventKeys.SubstitutionCancelled) =>
				"A substitute duty was cancelled. Check your school notifications for updates.",
			("SubstituteTeacher", AcademicNotificationEventKeys.SubstitutionAcknowledgementDue) =>
				"Please acknowledge your substitute duty for {{period_name}} on {{session_date}}.",
			("ConfiguredReviewer", AcademicNotificationEventKeys.SubstitutionAcknowledgementDue) =>
				"The substitute duty for {{period_name}} on {{session_date}} still needs acknowledgement.",
			(_, AcademicNotificationEventKeys.RoomApprovalRequested) =>
				"A booking for {{room_name}} on {{session_date}} from {{start_time}} to {{end_time}} needs your decision.",
			(_, AcademicNotificationEventKeys.RoomApproved) =>
				"Your booking for {{room_name}} on {{session_date}} from {{start_time}} to {{end_time}} was approved.",
			(_, AcademicNotificationEventKeys.RoomRejected) =>
				"Your room booking for {{session_date}} was declined. Open Room Availability to see the decision.",
			("Requester", AcademicNotificationEventKeys.RoomChanged) =>
				"Your booking is now for {{room_name}} on {{session_date}} from {{start_time}} to {{end_time}}.",
			(_, AcademicNotificationEventKeys.RoomChanged) => "A room booking involving you changed.",
			(_, AcademicNotificationEventKeys.RoomCancelled) => "Your room booking for {{room_name}} on {{session_date}} was cancelled.",
			("PreviousTeacher", AcademicNotificationEventKeys.ClassTeacherReplaced or AcademicNotificationEventKeys.ClassTeacherRemoved) =>
				"Your class teacher assignment has ended.",
			("AssignedTeacher", AcademicNotificationEventKeys.ClassTeacherAssigned or AcademicNotificationEventKeys.ClassTeacherReplaced) =>
				"You have been assigned as class teacher for {{class_name}}.",
			(_, AcademicNotificationEventKeys.ClassTeacherAssigned or AcademicNotificationEventKeys.ClassTeacherReplaced or AcademicNotificationEventKeys.ClassTeacherRemoved) =>
				"The class teacher assignment for {{class_name}} has changed.",
			(_, AcademicNotificationEventKeys.SubjectAllocated) => "{{subject_name}} has been allocated for {{class_name}}.",
			("PreviousTeacher", AcademicNotificationEventKeys.SubjectTeacherChanged) => "Your teaching assignment has changed.",
			(_, AcademicNotificationEventKeys.SubjectTeacherChanged) => "The teaching assignment for {{subject_name}} in {{class_name}} has changed.",
			(_, AcademicNotificationEventKeys.SubjectWithdrawn) => "{{subject_name}} has been withdrawn for {{class_name}}.",
			(_, AcademicNotificationEventKeys.SyllabusPublished) => "A syllabus chapter for {{subject_name}} is available.",
			(_, AcademicNotificationEventKeys.SyllabusRevised) => "A published syllabus chapter for {{subject_name}} has been updated.",
			("PreviousTeacher", AcademicNotificationEventKeys.ElectiveLockedSelectionCorrected) => "An elective teaching assignment has changed.",
			(_, AcademicNotificationEventKeys.ElectiveLockedSelectionCorrected) => "A confirmed elective assignment has been updated.",
			(_, AcademicNotificationEventKeys.ElectiveSelectionConfirmed) => "An elective assignment has been confirmed.",
			(_, AcademicNotificationEventKeys.LessonPlanSubmitted) => "Lesson plans awaiting review: {{lesson_plan_count}}.",
			(_, AcademicNotificationEventKeys.LessonPlanApproved) => "Your lesson plan has been approved.",
			(_, AcademicNotificationEventKeys.LessonPlanChangesRequested) => "Changes have been requested for your lesson plan.",
			(_, AcademicNotificationEventKeys.LessonPlanRejected) => "Your lesson plan was reviewed and rejected.",
			(_, AcademicNotificationEventKeys.DiaryFollowUpRequested) => "A follow-up was requested for a submitted teacher diary.",
			(_, AcademicNotificationEventKeys.CalendarPublished) => "{{event_title}} is now available. Open your school notifications for details.",
			(_, AcademicNotificationEventKeys.CalendarEventChanged) => "{{event_title}} has changed. Check your school notifications for details.",
			(_, AcademicNotificationEventKeys.CalendarEventCancelled) => "{{event_title}} on {{event_date}} has been cancelled.",
			(_, AcademicNotificationEventKeys.CalendarHolidayChanged) => "The holiday schedule for {{event_title}} changed. {{change_summary}}",
			(_, AcademicNotificationEventKeys.CalendarEventReminder) => "Reminder for {{event_title}} on {{event_date}}.",
			("Guardian" or "StudentAccount", AcademicNotificationEventKeys.SummaryWeekly) =>
				"Learning activity for {{student_name}} from {{summary_period}}. Homework submissions: {{homework_submission_count}}. Assignment submissions: {{assignment_submission_count}}.",
			(_, AcademicNotificationEventKeys.SummaryWeekly) =>
				"Learning activity for {{class_name}} from {{summary_period}}. Homework submissions: {{homework_submission_count}}. Assignment submissions: {{assignment_submission_count}}.",
			(_, AcademicNotificationEventKeys.Student360GuardianMessage) =>
				"Please contact the school to discuss an academic update.",
			("ClassTeacher", AcademicNotificationEventKeys.Student360MeetingRequested) =>
				"Please contact the school office to coordinate an academic meeting.",
			(_, AcademicNotificationEventKeys.Student360MeetingRequested) =>
				"The school would like to arrange an academic meeting. Please contact the school to agree on a time.",
			(_, AcademicNotificationEventKeys.SettingsOperationalImpact) => "{{setting_name}} changed for {{class_name}}. {{impact_summary}}",
			(_, AcademicNotificationEventKeys.ReportExportReady) => "Your academic report export is ready. Sign in to view it.",
			(_, AcademicNotificationEventKeys.ReportExportFailed) => "Your academic report export could not be completed. Sign in to review the export.",
			(_, AcademicNotificationEventKeys.CalendarEmergencyClosureDeclared or AcademicNotificationEventKeys.CalendarEmergencyClosureChanged) =>
				"{{event_title}} on {{event_date}}. {{change_summary}}",
			(_, AcademicNotificationEventKeys.ProgressBehindSchedule) => "Review the incomplete chapters for {{subject_name}} in {{class_name}} ({{chapter_count}}).",
			(_, AcademicNotificationEventKeys.ProgressMilestoneReached) => "Review chapters that reached {{milestone_percentage}}% for {{subject_name}} in {{class_name}} ({{chapter_count}}).",
			(_, AcademicNotificationEventKeys.MarksSubmitted) => "Marks for {{subject_name}} in {{exam_name}} are ready for review.",
			(_, AcademicNotificationEventKeys.MarksChangesRequested) => "A correction was requested for {{subject_name}} in {{exam_name}}.",
			(_, AcademicNotificationEventKeys.ResultPublished) => "A result is available. Sign in to ShikshaMitra to view it.",
			(_, AcademicNotificationEventKeys.ExamTimetablePublished) => "The timetable for {{exam_name}} is available. Sign in to view your exam dates.",
			(_, AcademicNotificationEventKeys.ExamReminder) => "Your scheduled sitting for {{exam_name}} starts at {{exam_date}}.",
			("AssignedTeacher", AcademicNotificationEventKeys.SeatingPublished) => "Seating is available for an exam you teach. Sign in to view it.",
			(_, AcademicNotificationEventKeys.SeatingPublished) => "Your seating plan is available. Sign in to view your seat.",
			(_, StudentNotificationEventKeys.LowAttendanceDigest) =>
				"Number of students below the attendance target in {{class_name}}, {{division_name}}, from {{week_start}} to {{week_end}}: {{student_count}}. Open Attendance Reports for details.",
			(_, StudentNotificationEventKeys.RegisterUnsubmitted) =>
				"The attendance register for {{class_name}}, {{division_name}}, is still unsubmitted for {{attendance_date}}. Open Take Attendance to submit it.",
			(_, StudentNotificationEventKeys.AbsenceRecorded) => "{{student_name}} was marked absent on {{attendance_date}}.",
			(_, StudentNotificationEventKeys.AbsenceUpdated) => "{{student_name}}'s attendance for {{attendance_date}} was corrected.",
			(_, StudentNotificationEventKeys.LeaveApproved) => "{{student_name}}'s leave request starting {{leave_date}} was approved.",
			(_, StudentNotificationEventKeys.LeaveRejected) => "{{student_name}}'s leave request starting {{leave_date}} was rejected.",
			(_, StudentNotificationEventKeys.ParentRegistrationReadyForReview) => "A parent handed in registration information. Open the application to review it.",
			(_, StudentNotificationEventKeys.OnboardingCaseReady) => "An admission was finalized. Open Student Setup to continue onboarding.",
			(_, StudentNotificationEventKeys.OnboardingLoginDeliveryFailed) => "A requested login email failed. Review the delivery status in Student Setup.",
			_ => subject + "."
		};
		if (FinanceNotificationEventKeys.Contains(definition.EventKey) || TransportNotificationEventKeys.Contains(definition.EventKey))
			return new(subject, message + "\n{{school_name}}");

		var body = channel == CommunicationChannelType.WebPush ? "An academic update is available. Open the school website for details." :
			$"Hello {{{{recipient_name}}}},\n{message}\nView details: {{{{source_link}}}}\n{{{{school_name}}}}";
		if (channel == CommunicationChannelType.Email)
			body = $"<p>Hello {{{{recipient_name}}}},</p><p>{message}</p><p><a href=\"{{{{source_link}}}}\">View details</a></p><p>{{{{school_name}}}}</p>";
		return new(subject, body);
	}
	[GeneratedRegex("([a-z])([A-Z])", RegexOptions.CultureInvariant)]
	private static partial Regex Words();
}
