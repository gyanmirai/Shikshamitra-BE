using FluentValidation;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public class AutomatedNotificationsSettingsDtoValidator : AbstractValidator<AutomatedNotificationsSettingsDto>
{
	public AutomatedNotificationsSettingsDtoValidator()
	{
		RuleFor(x => x.EmployeeAttendanceStatusType).IsInEnum();

		RuleFor(x => x.NotificationMethods)
			.Must(methods => methods is { Count: 1 } && methods.Contains(NotificationMethodType.Email))
			.WithMessage("Attendance notifications support email only.");
	}
}
