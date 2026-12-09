using Volo.Abp.Settings;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Payroll.SalarySlips;

namespace ShikshaMitra.Settings;

public class ShikshaMitraSettingDefinitionProvider : SettingDefinitionProvider
{
	public override void Define(ISettingDefinitionContext context)
	{
		context.Add(new SettingDefinition("ShikshaMitra.HR.Reporting.TimeZone", "Asia/Kolkata", isVisibleToClients: false));
		context.Add(new SettingDefinition(NotificationSettingNames.SchoolTimeZone, "Asia/Kolkata", isVisibleToClients: false));
		context.Add(new SettingDefinition(PayrollRegisterLayoutSetting.Name, isVisibleToClients: false, isInherited: false)
			.WithProviders(UserSettingValueProvider.ProviderName));
		foreach (var name in new[] { ToastPreferenceSettings.Position, ToastPreferenceSettings.ButtonMode, ToastPreferenceSettings.DisplayTime })
			context.Add(new SettingDefinition(name, isVisibleToClients: false, isInherited: false)
				.WithProviders(UserSettingValueProvider.ProviderName));
	}
}
