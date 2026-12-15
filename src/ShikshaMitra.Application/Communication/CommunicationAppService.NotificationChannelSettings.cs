using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Settings;
using Volo.Abp;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private const string NotificationChannelSetting = ShikshaMitraSettingDefinitionProvider.NotificationChannels;
	private ISettingManager Settings => LazyServiceProvider.LazyGetRequiredService<ISettingManager>();

	public async Task<int[]> GetNotificationChannelSettingsAsync()
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ProviderSettings.View);
		return Array.ConvertAll(await ReadNotificationChannelsAsync(), channel => (int)channel);
	}

	public async Task<int[]> UpdateNotificationChannelSettingsAsync(CommunicationChannelType[] channels)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ProviderSettings.View);
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Settings_ProviderSettings.Add);
		var allowed = SupportedNotificationChannels();
		if (channels.Except(allowed).Any())
			throw new BusinessException("Communication:NotificationChannelInvalid");

		var selected = allowed.Intersect(channels).ToArray();
		await Settings.SetForTenantAsync(CurrentTenant.GetId(), NotificationChannelSetting,
			JsonSerializer.Serialize(selected, JsonOptions), forceToSet: true);
		return Array.ConvertAll(selected, channel => (int)channel);
	}

	public async Task<List<CommunicationOptionDto>> GetNotificationChannelOptionsAsync(Guid academicYearId)
	{
		await RequireAcademicAudienceLookupAsync(academicYearId);
		return (await ReadNotificationChannelsAsync())
			.Select(channel => new CommunicationOptionDto
			{
				Id = ((int)channel).ToString(),
				Name = channel.ToString(),
				Label = NotificationChannelLabel(channel)
			}).ToList();
	}

	private async Task<CommunicationChannelType[]> ReadNotificationChannelsAsync()
	{
		var stored = await Settings.GetOrNullForTenantAsync(NotificationChannelSetting, CurrentTenant.GetId(), fallback: false);
		return stored is null
			? [CommunicationChannelType.InApp]
			: JsonSerializer.Deserialize<CommunicationChannelType[]>(stored, JsonOptions) ?? [];
	}

	private static List<CommunicationChannelType> SupportedNotificationChannels() =>
		[CommunicationChannelType.Sms, CommunicationChannelType.InApp, CommunicationChannelType.WhatsApp, CommunicationChannelType.Email];

	private static string NotificationChannelLabel(CommunicationChannelType channel) => channel switch
	{
		CommunicationChannelType.InApp => "In-App",
		CommunicationChannelType.Sms => "SMS",
		_ => channel.ToString()
	};
}
