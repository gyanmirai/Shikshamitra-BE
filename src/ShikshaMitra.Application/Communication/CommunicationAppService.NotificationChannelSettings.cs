using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Settings;
using Volo.Abp;
using Volo.Abp.MultiTenancy;
using Volo.Abp.DependencyInjection;
using Volo.Abp.SettingManagement;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	internal const string SmsUnavailableCode = "Communication:SmsUnavailable";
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
		if (channels.Contains(CommunicationChannelType.Sms))
			throw new BusinessException(SmsUnavailableCode);
		var allowed = SupportedNotificationChannels().Where(channel => channel != CommunicationChannelType.Sms);
		if (channels.Except(allowed).Any())
			throw new BusinessException("Communication:NotificationChannelInvalid");

		var selected = allowed.Intersect(channels).ToArray();
		await Settings.SetForTenantAsync(CurrentTenant.GetId(), NotificationChannelSetting,
			JsonSerializer.Serialize(selected, JsonOptions), forceToSet: true);
		return Array.ConvertAll(selected, channel => (int)channel);
	}

	public async Task<List<CommunicationOptionDto>> GetNotificationChannelOptionsAsync(Guid academicYearId)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.Add);
		await RequireCampaignAcademicYearAsync(academicYearId);
		return (await ReadNotificationChannelsAsync())
			.Select(channel => new CommunicationOptionDto
			{
				Id = ((int)channel).ToString(),
				Name = channel.ToString(),
				Label = NotificationChannelLabel(channel)
			}).ToList();
	}

	private Task<CommunicationChannelType[]> ReadNotificationChannelsAsync() =>
		LazyServiceProvider.LazyGetRequiredService<ConfiguredCommunicationChannels>().ReadAsync();

	private static List<CommunicationChannelType> SupportedNotificationChannels() =>
		[CommunicationChannelType.Sms, CommunicationChannelType.InApp, CommunicationChannelType.WhatsApp, CommunicationChannelType.Email];

	private static string NotificationChannelLabel(CommunicationChannelType channel) => channel switch
	{
		CommunicationChannelType.InApp => "In-App",
		CommunicationChannelType.Sms => "SMS",
		_ => channel.ToString()
	};
}

public sealed class ConfiguredCommunicationChannels(ISettingManager settings, ICurrentTenant tenant) : ITransientDependency
{
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
	{
		Converters = { new JsonStringEnumConverter() }
	};

	internal async Task<CommunicationChannelType[]> ReadAsync()
	{
		var stored = await settings.GetOrNullForTenantAsync(ShikshaMitraSettingDefinitionProvider.NotificationChannels,
			tenant.GetId(), fallback: false);
		var channels = stored is null
			? [CommunicationChannelType.InApp]
			: JsonSerializer.Deserialize<CommunicationChannelType[]>(stored, Json) ?? [];
		return channels.Where(channel => channel != CommunicationChannelType.Sms).ToArray();
	}
}
