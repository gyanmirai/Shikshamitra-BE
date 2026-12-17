using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves;
using System.Runtime.CompilerServices;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AutomatedNotificationsSettingsToAutomatedNotificationsSettingsDtoMapper : MapperBase<AutomatedNotificationsSettings, AutomatedNotificationsSettingsDto>
{
	public override partial AutomatedNotificationsSettingsDto Map(AutomatedNotificationsSettings source);

	public override partial void Map(AutomatedNotificationsSettings source, AutomatedNotificationsSettingsDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false,
	IncludedMembers = MemberVisibility.All,
	IncludedConstructors = MemberVisibility.All)]
public partial class AutomatedNotificationsSettingsDtoToAutomatedNotificationsSettingsMapper : MapperBase<AutomatedNotificationsSettingsDto, AutomatedNotificationsSettings>
{
	[ObjectFactory]
	private static AutomatedNotificationsSettings CreateDestination() => InvokeConstructor();

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern AutomatedNotificationsSettings InvokeConstructor();

	public override AutomatedNotificationsSettings Map(AutomatedNotificationsSettingsDto source)
	{
		var destination = Create(source);
		EntityHelper.TrySetId(destination, () => source.Id);
		return destination;
	}

	[MapperIgnoreTarget(nameof(AutomatedNotificationsSettings.Id))]
	private partial AutomatedNotificationsSettings Create(AutomatedNotificationsSettingsDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	private partial void MapWritableMembers(AutomatedNotificationsSettingsDto source, AutomatedNotificationsSettings destination);

	public override void Map(AutomatedNotificationsSettingsDto source, AutomatedNotificationsSettings destination)
	{
		MapWritableMembers(source, destination);
		EntityHelper.TrySetId(destination, () => source.Id);
	}
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class NotificationInfoToNotificationInfoDtoMapper : MapperBase<NotificationInfo, NotificationInfoDto>
{
	public override partial NotificationInfoDto Map(NotificationInfo source);

	public override partial void Map(NotificationInfo source, NotificationInfoDto destination);
}
