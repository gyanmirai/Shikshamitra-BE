using System;

namespace ShikshaMitra.Communication.Notifications;

public static class NotificationCampaignTypes
{
	public const string Academic = "AcademicNotification";
	public const string AcademicNormalized = "academicnotification";
	public const string AcademicTemplateTestSource = "Academic.NotificationTemplateTest";
	public const string Student = "StudentNotification";
	public const string StudentNormalized = "studentnotification";
	public static bool IsWorkflowOwned(string? value) => IsAcademic(value) || string.Equals(value?.Trim(), Student, StringComparison.OrdinalIgnoreCase);
	public static bool IsAcademic(string? value) => string.Equals(value?.Trim(), Academic, StringComparison.OrdinalIgnoreCase);
}
