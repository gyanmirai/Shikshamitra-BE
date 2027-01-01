using System;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication;
using ShikshaMitra.Settings;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Xunit;

namespace ShikshaMitra.CommunicationTests;

public class ConfiguredCommunicationChannels_Tests
{
	[Theory]
	[InlineData("[\"Sms\",\"InApp\",\"Email\"]")]
	[InlineData("[1,3,2]")]
	public async Task Legacy_sms_setting_does_not_enable_the_unavailable_channel(string stored)
	{
		var tenant = Substitute.For<ICurrentTenant>();
		tenant.Id.Returns(Guid.NewGuid());
		var settings = Substitute.For<ISettingManager>();
		settings.GetOrNullForTenantAsync(ShikshaMitraSettingDefinitionProvider.NotificationChannels,
			tenant.GetId(), fallback: false).Returns(Task.FromResult<string?>(stored));

		var channels = await new ConfiguredCommunicationChannels(settings, tenant).ReadAsync();
		channels.ShouldBe([CommunicationChannelType.InApp, CommunicationChannelType.Email]);
	}
}
