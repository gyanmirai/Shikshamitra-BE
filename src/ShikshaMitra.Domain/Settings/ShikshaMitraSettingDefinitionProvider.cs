using System.Linq;
using Volo.Abp.Settings;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Payroll.SalarySlips;

namespace ShikshaMitra.Settings;

public class ShikshaMitraSettingDefinitionProvider : SettingDefinitionProvider
{
	// Keep the existing storage key so schools retain their saved channel selections.
	public const string NotificationChannels = "ShikshaMitra.Communication.AnnouncementChannels";
	public const string TransportSchoolLocation = "ShikshaMitra.Transport.SchoolLocation";
	public const string CanonicalPunchWritesEnabled = "ShikshaMitra.HR.CanonicalPunchWritesEnabled";
	public const string ShiftRelativeHalfDayWritesEnabled = "ShikshaMitra.HR.ShiftRelativeHalfDayWritesEnabled";
	public const string HrReportingTimeZone = "ShikshaMitra.HR.Reporting.TimeZone";
	public const string DefaultHrReportingTimeZone = "Asia/Kolkata";

	public override void Define(ISettingDefinitionContext context)
	{
		context.Add(new SettingDefinition(NotificationChannels, isVisibleToClients: false, isInherited: false)
			.WithProviders(TenantSettingValueProvider.ProviderName));
		context.Add(new SettingDefinition(TransportSchoolLocation, isVisibleToClients: false, isInherited: false)
			.WithProviders(TenantSettingValueProvider.ProviderName));
		context.Add(new SettingDefinition(HrReportingTimeZone, DefaultHrReportingTimeZone, isVisibleToClients: false));
		context.Add(new SettingDefinition(CanonicalPunchWritesEnabled, "false", isVisibleToClients: false, isInherited: false)
			.WithProviders(TenantSettingValueProvider.ProviderName));
		context.Add(new SettingDefinition(ShiftRelativeHalfDayWritesEnabled, "false", isVisibleToClients: false, isInherited: false)
			.WithProviders(TenantSettingValueProvider.ProviderName));
		context.Add(new SettingDefinition(NotificationSettingNames.SchoolTimeZone, "Asia/Kolkata", isVisibleToClients: false));
		context.Add(new SettingDefinition(PayrollRegisterLayoutSetting.Name, isVisibleToClients: false, isInherited: false)
			.WithProviders(UserSettingValueProvider.ProviderName));
		var legacyToastSettings = new[] { ToastPreferenceSettings.Position, ToastPreferenceSettings.ButtonMode, ToastPreferenceSettings.DisplayTime };
		foreach (var name in legacyToastSettings.Concat(ToastPreferenceSettings.Severities.Select(ToastPreferenceSettings.Notification)))
			context.Add(new SettingDefinition(name, isVisibleToClients: false, isInherited: false)
				.WithProviders(UserSettingValueProvider.ProviderName));
	}
}
