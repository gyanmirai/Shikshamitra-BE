using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Notifications;

[ExposeServices(typeof(StudentNotificationCatalogue), typeof(INotificationEventDefinitionProvider))]
public sealed class StudentNotificationCatalogue : INotificationEventDefinitionProvider, IScopedDependency
{
	private readonly Func<IEnumerable<INotificationSourceAdapter>> _adapters;
	private readonly Func<IEnumerable<INotificationDueSource>> _dueSources;

	public StudentNotificationCatalogue(IAbpLazyServiceProvider services)
	{
		_adapters = services.LazyGetRequiredService<IEnumerable<INotificationSourceAdapter>>;
		_dueSources = services.LazyGetRequiredService<IEnumerable<INotificationDueSource>>;
	}

	internal StudentNotificationCatalogue(IEnumerable<INotificationSourceAdapter> adapters,
		IEnumerable<INotificationDueSource>? dueSources = null)
	{
		_adapters = () => adapters;
		_dueSources = () => dueSources ?? [];
	}

	private static readonly IReadOnlyList<NotificationEventDefinition> Definitions = Array.AsReadOnly<NotificationEventDefinition>(
	[
		Define(StudentNotificationEventKeys.AbsenceRecorded, StudentNotificationEventKeys.AttendanceSource, "attendance_date"),
		Define(StudentNotificationEventKeys.AbsenceUpdated, StudentNotificationEventKeys.AttendanceSource, "attendance_date"),
		Define(StudentNotificationEventKeys.LeaveApproved, StudentNotificationEventKeys.LeaveSource, "leave_date"),
		Define(StudentNotificationEventKeys.LeaveRejected, StudentNotificationEventKeys.LeaveSource, "leave_date"),
		DefineStaff(StudentNotificationEventKeys.RegisterUnsubmitted, StudentNotificationEventKeys.RegisterSource,
			new NotificationVariableDefinition("attendance_date", NotificationVariableType.Date, true, NotificationVariableSensitivity.Personal)),
		DefineLifecycle(StudentNotificationEventKeys.ParentRegistrationReadyForReview, "Admissions", StudentNotificationEventKeys.ParentRegistrationSource, "AdmissionsStaff"),
		DefineLifecycle(StudentNotificationEventKeys.OnboardingCaseReady, "Onboarding", StudentNotificationEventKeys.OnboardingCaseSource, "OnboardingStaff"),
		DefineLifecycle(StudentNotificationEventKeys.OnboardingLoginDeliveryFailed, "Onboarding", StudentNotificationEventKeys.OnboardingLoginDeliverySource, "OnboardingStaff")
	]);

	public IReadOnlyList<NotificationEventDefinition> GetAll() => Definitions;

	public NotificationEventDefinition Get(string eventKey) => Definitions.SingleOrDefault(x => x.EventKey == eventKey)
		?? throw new BusinessException(NotificationErrorCodes.EventUnknown);

	public NotificationSourceAvailability GetAvailability(string eventKey)
	{
		var definition = Get(eventKey);
		var hasAdapter = _adapters().Count(x => x.EventKeys.Contains(definition.EventKey)) == 1;
		var hasScheduler = definition.TriggerType != NotificationTriggerType.Due ||
			_dueSources().Count(x => x.SourceType == definition.SourceType && x.ScheduledEventKeys.Contains(eventKey)) == 1;
		return hasAdapter && hasScheduler ? new(true, null) : new(false, NotificationErrorCodes.SourceUnavailable);
	}

	private static NotificationEventDefinition DefineLifecycle(string eventKey, string category, string sourceType, string staff) =>
		new(eventKey, category, sourceType, sourceType, 1, NotificationTriggerType.Change, NotificationDeliveryProfile.Internal,
			Array.AsReadOnly(new[] { staff }), Array.AsReadOnly(new[] { CommunicationChannelType.InApp }),
			Array.AsReadOnly<NotificationVariableDefinition>(
			[
				new("school_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
				new("recipient_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Personal),
				new("source_link", NotificationVariableType.Link, true, NotificationVariableSensitivity.AuthenticatedLink)
			]), []);

	private static NotificationEventDefinition DefineStaff(string eventKey, string sourceType, params NotificationVariableDefinition[] details) =>
		new(eventKey, "Attendance", sourceType, sourceType, 1, NotificationTriggerType.Due, NotificationDeliveryProfile.Internal,
			Array.AsReadOnly(new[] { "AssignedTeacher" }), Array.AsReadOnly(new[] { CommunicationChannelType.InApp }),
			Array.AsReadOnly<NotificationVariableDefinition>(
			[
				new("school_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
				new("recipient_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Personal),
				new("source_link", NotificationVariableType.Link, true, NotificationVariableSensitivity.AuthenticatedLink),
				new("class_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Personal),
				new("division_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Personal),
				.. details
			]), []);

	private static NotificationEventDefinition Define(string eventKey, string sourceType, string dateVariable) =>
		new(eventKey, "Attendance", sourceType, sourceType, 1, NotificationTriggerType.Change, NotificationDeliveryProfile.Private,
			Array.AsReadOnly(new[] { "PrimaryGuardian" }), Array.AsReadOnly(new[] { CommunicationChannelType.InApp }),
			Array.AsReadOnly<NotificationVariableDefinition>(
			[
				new("school_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
				new("recipient_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Personal),
				new("source_link", NotificationVariableType.Link, true, NotificationVariableSensitivity.AuthenticatedLink),
				new("student_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Personal),
				new(dateVariable, NotificationVariableType.Date, true, NotificationVariableSensitivity.Personal)
			]), []);
}
