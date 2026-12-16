using Riok.Mapperly.Abstractions;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar.HolidayTypes;
using ShikshaMitra.HR.Calendar.Holidays;
using System;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.HR;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EventTypeToEventTypeDtoMapper : MapperBase<EventType, Calendar.EventTypes.EventTypeDto>
{
	public override partial Calendar.EventTypes.EventTypeDto Map(EventType source);

	public override partial void Map(EventType source, Calendar.EventTypes.EventTypeDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class HolidayTypeToHolidayTypeDtoMapper : MapperBase<HolidayType, ShikshaMitra.HR.Calendar.HolidayTypeDto>
{
	public override partial ShikshaMitra.HR.Calendar.HolidayTypeDto Map(HolidayType source);

	public override partial void Map(HolidayType source, ShikshaMitra.HR.Calendar.HolidayTypeDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class HolidayToHolidayDtoMapper : MapperBase<Holiday, Application.Contracts.HR.Calendar.Holidays.HolidayDto>
{
	public override Application.Contracts.HR.Calendar.Holidays.HolidayDto Map(Holiday source) => Create(source);

	[MapperIgnoreTarget(nameof(Application.Contracts.HR.Calendar.Holidays.HolidayDto.HolidayType))]
	[MapperIgnoreTarget(nameof(Application.Contracts.HR.Calendar.Holidays.HolidayDto.Status))]
	[MapPropertyFromSource(nameof(Application.Contracts.HR.Calendar.Holidays.HolidayDto.TenantId), Use = nameof(MapTenantId))]
	private partial Application.Contracts.HR.Calendar.Holidays.HolidayDto Create(Holiday source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Holiday source, Application.Contracts.HR.Calendar.Holidays.HolidayDto destination);

	private static Guid MapTenantId(Holiday source) => source.TenantId.GetValueOrDefault();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EventToEventDtoMapper : MapperBase<Event, Application.Contracts.HR.Calendar.Events.EventDto>
{
	public override Application.Contracts.HR.Calendar.Events.EventDto Map(Event source) => Create(source);

	[MapperIgnoreTarget(nameof(Application.Contracts.HR.Calendar.Events.EventDto.EventType))]
	[MapperIgnoreTarget(nameof(Application.Contracts.HR.Calendar.Events.EventDto.Status))]
	private partial Application.Contracts.HR.Calendar.Events.EventDto Create(Event source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Event source, Application.Contracts.HR.Calendar.Events.EventDto destination);
}
