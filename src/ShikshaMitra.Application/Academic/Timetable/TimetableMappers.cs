using Riok.Mapperly.Abstractions;
using ShikshaMitra.Academic.Timetable.RoomAvailability;
using ShikshaMitra.Academic.Timetable.Substitutions;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Mapperly;

namespace ShikshaMitra.Academic.Timetable;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class RoomReservationToRoomReservationDtoMapper : MapperBase<RoomReservation, RoomReservationDto>
{
	public override RoomReservationDto Map(RoomReservation source) => Create(source);

	[MapperIgnoreTarget(nameof(RoomReservationDto.RoomName))]
	[MapperIgnoreTarget(nameof(RoomReservationDto.BuildingName))]
	[MapperIgnoreTarget(nameof(RoomReservationDto.RecurringUntilDate))]
	[MapperIgnoreTarget(nameof(RoomReservationDto.RequestedBy))]
	[MapperIgnoreTarget(nameof(RoomReservationDto.CanReview))]
	private partial RoomReservationDto Create(RoomReservation source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(RoomReservation source, RoomReservationDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class ConflictCheckResultToConflictCheckResultDtoMapper : MapperBase<ConflictCheckResult, ConflictCheckResultDto>
{
	public override ConflictCheckResultDto Map(ConflictCheckResult source) => Create(source);

	[MapPropertyFromSource(nameof(ConflictCheckResultDto.Conflicts), Use = nameof(MapConflicts))]
	private partial ConflictCheckResultDto Create(ConflictCheckResult source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(ConflictCheckResult source, ConflictCheckResultDto destination);

	private static List<global::ShikshaMitra.Academic.Timetable.RoomAvailability.ConflictItemDto> MapConflicts(ConflictCheckResult source) =>
		(source.Conflicts)?.Select(new ConflictItemToConflictItemDtoMapper().Map).ToList() ?? [];
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class ValidationPassToValidationPassDtoMapper : MapperBase<ValidationPass, ValidationPassDto>
{
	public override partial ValidationPassDto Map(ValidationPass source);

	public override partial void Map(ValidationPass source, ValidationPassDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class ConflictItemToConflictItemDtoMapper : MapperBase<ConflictItem, ConflictItemDto>
{
	public override partial ConflictItemDto Map(ConflictItem source);

	public override partial void Map(ConflictItem source, ConflictItemDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class SuggestedRoomToSuggestedRoomDtoMapper : MapperBase<SuggestedRoom, SuggestedRoomDto>
{
	public override SuggestedRoomDto Map(SuggestedRoom source) => Create(source);

	[MapperIgnoreTarget(nameof(SuggestedRoomDto.BuildingName))]
	[MapperIgnoreTarget(nameof(SuggestedRoomDto.FloorName))]
	[MapperIgnoreTarget(nameof(SuggestedRoomDto.Type))]
	private partial SuggestedRoomDto Create(SuggestedRoom source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(SuggestedRoom source, SuggestedRoomDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class RoomMaintenanceBlockToRoomMaintenanceBlockDtoMapper : MapperBase<RoomMaintenanceBlock, RoomMaintenanceBlockDto>
{
	public override RoomMaintenanceBlockDto Map(RoomMaintenanceBlock source) => Create(source);

	[MapperIgnoreTarget(nameof(RoomMaintenanceBlockDto.RoomName))]
	private partial RoomMaintenanceBlockDto Create(RoomMaintenanceBlock source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(RoomMaintenanceBlock source, RoomMaintenanceBlockDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class RoomAuditLogToRoomAuditLogDtoMapper : MapperBase<RoomAuditLog, RoomAuditLogDto>
{
	public override RoomAuditLogDto Map(RoomAuditLog source) => Create(source);

	[MapProperty(nameof(RoomAuditLog.UserName), nameof(RoomAuditLogDto.User))]
	[MapProperty(nameof(RoomAuditLog.Timestamp), nameof(RoomAuditLogDto.DateTime))]
	[MapperIgnoreTarget(nameof(RoomAuditLogDto.RoomName))]
	private partial RoomAuditLogDto Create(RoomAuditLog source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(RoomAuditLog source, RoomAuditLogDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class TeacherAvailabilityToTeacherAvailabilityDtoMapper : MapperBase<TeacherAvailability, TeacherAvailabilityDto>
{
	public override TeacherAvailabilityDto Map(TeacherAvailability source) => Create(source);

	[MapPropertyFromSource(nameof(TeacherAvailabilityDto.StartTime), Use = nameof(MapStartTime))]
	[MapPropertyFromSource(nameof(TeacherAvailabilityDto.EndTime), Use = nameof(MapEndTime))]
	[MapPropertyFromSource(nameof(TeacherAvailabilityDto.AvailabilityStatus), Use = nameof(MapAvailabilityStatus))]
	[MapPropertyFromSource(nameof(TeacherAvailabilityDto.SourceType), Use = nameof(MapSourceType))]
	[MapperIgnoreTarget(nameof(TeacherAvailabilityDto.CoveredLectureCount))]
	[MapperIgnoreTarget(nameof(TeacherAvailabilityDto.UncoveredLectureCount))]
	[MapperIgnoreTarget(nameof(TeacherAvailabilityDto.CanCreateSubstitution))]
	[MapperIgnoreTarget(nameof(TeacherAvailabilityDto.ActiveSubstitutionStatuses))]
	[MapperIgnoreTarget(nameof(TeacherAvailabilityDto.ActiveSubstitutionIds))]
	[MapperIgnoreTarget(nameof(TeacherAvailabilityDto.PendingSubstitutionIds))]
	private partial TeacherAvailabilityDto Create(TeacherAvailability source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(TeacherAvailability source, TeacherAvailabilityDto destination);

	private static string MapStartTime(TeacherAvailability src) =>
		src.StartTime.ToString("HH:mm");

	private static string MapEndTime(TeacherAvailability src) =>
		src.EndTime.ToString("HH:mm");

	private static string MapAvailabilityStatus(TeacherAvailability src) =>
		src.AvailabilityStatus.ToString();

	private static string MapSourceType(TeacherAvailability src) =>
		src.SourceType.ToString();
}
