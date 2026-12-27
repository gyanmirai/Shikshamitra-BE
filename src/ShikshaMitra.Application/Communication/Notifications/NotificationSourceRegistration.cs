using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Finance.Notifications;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.Students.Notifications;
using ShikshaMitra.Transport.Notifications;

namespace ShikshaMitra.Communication.Notifications;

internal interface INotificationSourceDefinition : INotificationSourceAdapter
{
	static abstract IReadOnlyCollection<string> SupportedEvents { get; }
}

// Capture and delivery check all registered keys for a unique match before loading the source.
// Only keys are shared. Resolve each selected source in the caller's scope and transaction.
internal sealed class DeferredNotificationSource<T>(IServiceProvider services) : INotificationSourceAdapter
	where T : class, INotificationSourceDefinition
{
	private readonly Lazy<T> _source = new(services.GetRequiredService<T>);

	public IReadOnlyCollection<string> EventKeys => T.SupportedEvents;

	public Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return _source.Value.LoadAsync(context, cancellationToken);
	}
}

internal static class NotificationSourceRegistration
{
	internal static void AddNotificationSources(this IServiceCollection services)
	{
		void Add<T>() where T : class, INotificationSourceDefinition =>
			services.AddTransient<INotificationSourceAdapter, DeferredNotificationSource<T>>();

		Add<AcademicCalendarEventCancelledSource>();
		Add<AcademicCalendarEventChangedSource>();
		Add<AcademicCalendarEventReminderSource>();
		Add<AcademicCalendarPublicationSource>();
		Add<AcademicEmergencyClosureNotificationSource>();
		Add<AcademicProgressDigestSource>();
		Add<AcademicReportNotificationSource>();
		Add<AcademicSettingsImpactNotificationSource>();
		Add<AcademicWeeklySummarySource>();
		Add<AssignmentPublicationSourceAdapter>();
		Add<ClassTeacherNotificationSource>();
		Add<ElectiveCorrectionNotificationSource>();
		Add<ElectiveSelectionNotification>();
		Add<ExamNotificationSource>();
		Add<HomeworkPublicationSourceAdapter>();
		Add<LearningTaskFeedbackSourceAdapter>();
		Add<LearningTaskReminderSourceAdapter>();
		Add<LearningTaskSubmissionDigestSourceAdapter>();
		Add<LessonPlanNotificationSource>();
		Add<MarksNotificationSource>();
		Add<ResultNotificationSource>();
		Add<RoomNotificationSource>();
		Add<SeatingNotificationSource>();
		Add<Student360NotificationSourceAdapter>();
		Add<SubjectAllocationNotificationSource>();
		Add<SubstitutionNotificationSource>();
		Add<SyllabusNotificationSource>();
		Add<TeacherDiaryNotificationSource>();
		Add<TimetableNotificationSource>();
		Add<SchoolScheduleNotificationSource>();
		Add<FinanceAuditNotificationSource>();
		Add<FinanceFeeReminderSource>();
		Add<FinancePaymentNotificationSource>();
		Add<HrLeaveNotificationSource>();
		Add<HrLeaveReminderNotificationSource>();
		Add<HrPayrollNotificationSource>();
		Add<HrPayslipNotificationSource>();
		Add<HrStaffNotificationSource>();
		Add<StudentAttendanceNotificationSource>();
		Add<StudentLifecycleNotificationSource>();
		Add<StudentRegisterReminderSource>();
		Add<TransportComplianceNotificationSource>();
		Add<TransportOfficeNotificationSource>();
		Add<TransportRequestNotificationSource>();
		Add<TransportRiderNotificationSource>();
		Add<TransportStaffNotificationSource>();
	}
}
