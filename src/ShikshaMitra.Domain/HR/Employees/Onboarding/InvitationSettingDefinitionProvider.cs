using Volo.Abp.Settings;

namespace ShikshaMitra.HR.Employees.Onboarding;

public class InvitationSettingDefinitionProvider : SettingDefinitionProvider
{
	public const string Introduction = "HR.Onboarding.InvitationIntroduction";

	public override void Define(ISettingDefinitionContext context) =>
		context.Add(new SettingDefinition(Introduction, isVisibleToClients: false, isInherited: false));
}
