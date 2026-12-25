using System;

namespace ShikshaMitra.Communication.Notifications;

public static class NotificationCampaignTypes
{
	public const string Academic = "AcademicNotification";
	public const string AcademicNormalized = "academicnotification";
	public const string AcademicTemplateTestSource = "Academic.NotificationTemplateTest";
	public const string Student = "StudentNotification";
	public const string StudentNormalized = "studentnotification";
	public const string Finance = "FinanceNotification";
	public const string FinanceNormalized = "financenotification";
	public const string Transport = "TransportNotification";
	public const string TransportNormalized = "transportnotification";
	public const string HR = "HRNotification";
	public const string HRNormalized = "hrnotification";

	public static string? ForModule(CommunicationSourceModule module) => module switch
	{
		CommunicationSourceModule.Academic => Academic,
		CommunicationSourceModule.Student => Student,
		CommunicationSourceModule.Finance => Finance,
		CommunicationSourceModule.Transport => Transport,
		CommunicationSourceModule.HR => HR,
		_ => null
	};

	public static bool IsWorkflowOwned(string? value) => value?.Trim().ToLowerInvariant() is
		AcademicNormalized or StudentNormalized or FinanceNormalized or TransportNormalized or HRNormalized;
	public static bool IsAcademic(string? value) => string.Equals(value?.Trim(), Academic, StringComparison.OrdinalIgnoreCase);
}
