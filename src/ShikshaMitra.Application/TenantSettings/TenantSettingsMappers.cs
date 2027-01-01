using Riok.Mapperly.Abstractions;
using ShikshaMitra.TenantSettings.AcademicSetups.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using System.Collections.Generic;
using System.Linq;
using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Mapperly;
using System.Runtime.CompilerServices;

namespace ShikshaMitra.TenantSettings;

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class BuildingToBuildingDtoMapper : MapperBase<Building, BuildingDto>
{
	public override BuildingDto Map(Building source) => Create(source);

	[MapPropertyFromSource(nameof(BuildingDto.Floors), Use = nameof(MapFloors))]
	private partial BuildingDto Create(Building source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Building source, BuildingDto destination);

	private static List<global::ShikshaMitra.TenantSettings.RoomsManagement.Buildings.FloorDto> MapFloors(Building source) =>
		source.Floors?.OrderBy(floor => floor.FloorNo)
			.ThenBy(floor => floor.Id)
			.Select(new FloorToFloorDtoMapper().Map)
			.ToList() ?? [];
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class FloorToFloorDtoMapper : MapperBase<Floor, FloorDto>
{
	public override FloorDto Map(Floor source) => Create(source);

	[MapperIgnoreTarget(nameof(FloorDto.RoomCount))]
	private partial FloorDto Create(Floor source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Floor source, FloorDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class RoomToRoomDtoMapper : MapperBase<Room, RoomDto>
{
	public override RoomDto Map(Room source) => Create(source);

	[MapperIgnoreTarget(nameof(RoomDto.DivisionBookingConflict))]
	[MapperIgnoreTarget(nameof(RoomDto.AssignedDivisions))]
	[MapperIgnoreTarget(nameof(RoomDto.BuildingName))]
	[MapperIgnoreTarget(nameof(RoomDto.FloorName))]
	[MapperIgnoreTarget(nameof(RoomDto.RoomTypeName))]
	[MapPropertyFromSource(nameof(RoomDto.Features), Use = nameof(MapFeatures))]
	[MapPropertyFromSource(nameof(RoomDto.ColumnRows), Use = nameof(MapColumnRows))]
	private partial RoomDto Create(Room source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Room source, RoomDto destination);

	private static List<string> MapFeatures(Room source) => source.Features?.ToList() ?? [];

	// Legacy rectangular rooms can have an empty array and still have saved columns.
	private static int[]? MapColumnRows(Room source) =>
		source.ColumnRows is { Length: 0 } && source.BenchesPerColumn > 0 ? null : source.ColumnRows?.ToArray();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class CreateUpdateRoomDtoToRoomMapper : MapperBase<CreateUpdateRoomDto, Room>
{
	public override Room Map(CreateUpdateRoomDto source) => Create(source);

	[MapperIgnoreTarget(nameof(Room.TenantId))]
	[MapperIgnoreTarget(nameof(Room.FloorSortOrder))]
	[MapperIgnoreTarget(nameof(Room.LastModificationTime))]
	[MapperIgnoreTarget(nameof(Room.LastModifierId))]
	[MapperIgnoreTarget(nameof(Room.CreationTime))]
	[MapperIgnoreTarget(nameof(Room.CreatorId))]
	[MapperIgnoreTarget(nameof(Room.ExtraProperties))]
	[MapperIgnoreTarget(nameof(Room.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(Room.Id))]
	[MapPropertyFromSource(nameof(Room.Features), Use = nameof(MapFeatures))]
	[MapPropertyFromSource(nameof(Room.ColumnRows), Use = nameof(MapColumnRows))]
	private partial Room Create(CreateUpdateRoomDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(CreateUpdateRoomDto source, Room destination);

	private static List<string> MapFeatures(CreateUpdateRoomDto source) => source.Features?.ToList() ?? [];

	private static int[]? MapColumnRows(CreateUpdateRoomDto source) => source.ColumnRows?.ToArray();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class AcademicYearToAcademicYearDtoMapper : MapperBase<AcademicYear, AcademicYearDto>
{
	public override AcademicYearDto Map(AcademicYear source) => Create(source);

	[MapProperty(nameof(AcademicYear.StartDate), nameof(AcademicYearDto.StartYear))]
	[MapProperty(nameof(AcademicYear.EndDate), nameof(AcademicYearDto.EndYear))]
	private partial AcademicYearDto Create(AcademicYear source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(AcademicYear source, AcademicYearDto destination);
}

public sealed class CreateUpdateAcademicYearDtoToAcademicYearMapper : MapperBase<CreateUpdateAcademicYearDto, AcademicYear>
{
	public override AcademicYear Map(CreateUpdateAcademicYearDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateAcademicYearDto source, AcademicYear destination)
	{
		SetName(destination, source.Name);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Name")]
	private static extern void SetName(global::ShikshaMitra.TenantSettings.AcademicYears.AcademicYear destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern AcademicYear CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EducationBoardToEducationBoardDtoMapper : MapperBase<EducationBoard, EducationBoardDto>
{
	public override EducationBoardDto Map(EducationBoard source) => Create(source);

	[MapPropertyFromSource(nameof(EducationBoardDto.EducationMediums), Use = nameof(MapEducationMediums))]
	private partial EducationBoardDto Create(EducationBoard source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EducationBoard source, EducationBoardDto destination);

	private static List<global::ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums.EducationMediumDto> MapEducationMediums(EducationBoard source) =>
		(source.EducationMediums)?.Select(new EducationMediumToEducationMediumDtoMapper().Map).ToList() ?? [];
}

public sealed class CreateUpdateEducationBoardDtoToEducationBoardMapper : MapperBase<CreateUpdateEducationBoardDto, EducationBoard>
{
	public override EducationBoard Map(CreateUpdateEducationBoardDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateEducationBoardDto source, EducationBoard destination)
	{
		SetType(destination, source.Type);
		SetStartDate(destination, source.StartDate);
		SetEndDate(destination, source.EndDate);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Type")]
	private static extern void SetType(global::ShikshaMitra.TenantSettings.EducationBoards.EducationBoard destination, global::ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards.EducationBoardType value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_StartDate")]
	private static extern void SetStartDate(global::ShikshaMitra.TenantSettings.EducationBoards.EducationBoard destination, DateTime value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EndDate")]
	private static extern void SetEndDate(global::ShikshaMitra.TenantSettings.EducationBoards.EducationBoard destination, DateTime value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern EducationBoard CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EducationMediumStageToEducationMediumStageDtoMapper : MapperBase<EducationMediumStage, EducationMediumStageDto>
{
	public override EducationMediumStageDto Map(EducationMediumStage source) => Create(source);

	[MapPropertyFromSource(nameof(EducationMediumStageDto.Standards), Use = nameof(MapStandards))]
	[MapPropertyFromSource(nameof(EducationMediumStageDto.BannerPicture), Use = nameof(MapBannerPicture))]
	private partial EducationMediumStageDto Create(EducationMediumStage source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EducationMediumStage source, EducationMediumStageDto destination);

	private static List<global::ShikshaMitra.TenantSettings.AcademicSetups.Standards.StandardDto> MapStandards(EducationMediumStage src) =>
		((src.Standards ?? new List<Standard>()).OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id))?.Select(new StandardToStandardDtoMapper().Map).ToList() ?? [];

	private static byte[] MapBannerPicture(EducationMediumStage source) => source.BannerPicture?.ToArray() ?? [];
}

public sealed class CreateUpdateEducationMediumStageDtoToEducationMediumStageMapper : MapperBase<CreateUpdateEducationMediumStageDto, EducationMediumStage>
{
	public override EducationMediumStage Map(CreateUpdateEducationMediumStageDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateEducationMediumStageDto source, EducationMediumStage destination)
	{
		SetEducationMediumId(destination, source.EducationMediumId);
		SetName(destination, source.Name);
		SetBannerPicture(destination, source.BannerPicture?.ToArray() ?? []);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EducationMediumId")]
	private static extern void SetEducationMediumId(global::ShikshaMitra.TenantSettings.EducationBoards.EducationMediumStage destination, Guid value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Name")]
	private static extern void SetName(global::ShikshaMitra.TenantSettings.EducationBoards.EducationMediumStage destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_BannerPicture")]
	private static extern void SetBannerPicture(global::ShikshaMitra.TenantSettings.EducationBoards.EducationMediumStage destination, Byte[] value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern EducationMediumStage CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class EducationMediumToEducationMediumDtoMapper : MapperBase<EducationMedium, EducationMediumDto>
{
	public override EducationMediumDto Map(EducationMedium source) => Create(source);

	[MapPropertyFromSource(nameof(EducationMediumDto.EducationMediumStages), Use = nameof(MapEducationMediumStages))]
	private partial EducationMediumDto Create(EducationMedium source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(EducationMedium source, EducationMediumDto destination);

	private static List<global::ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums.EducationMediumStageDto> MapEducationMediumStages(EducationMedium src) =>
		(src.EducationMediumStages ?? []).OrderBy(stage => stage.SortOrder)
			.ThenBy(stage => stage.Name)
			.ThenBy(stage => stage.Id)
			.Select(new EducationMediumStageToEducationMediumStageDtoMapper().Map)
			.ToList();
}

public sealed class CreateUpdateEducationMediumDtoToEducationMediumMapper : MapperBase<CreateUpdateEducationMediumDto, EducationMedium>
{
	public override EducationMedium Map(CreateUpdateEducationMediumDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateEducationMediumDto source, EducationMedium destination)
	{
		SetName(destination, source.Name);
		SetEducationBoardId(destination, source.EducationBoardId);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Name")]
	private static extern void SetName(global::ShikshaMitra.TenantSettings.EducationMediums.EducationMedium destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EducationBoardId")]
	private static extern void SetEducationBoardId(global::ShikshaMitra.TenantSettings.EducationMediums.EducationMedium destination, Guid value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern EducationMedium CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class StandardToStandardDtoMapper : MapperBase<Standard, StandardDto>
{
	public override StandardDto Map(Standard source) => Create(source);

	[MapPropertyFromSource(nameof(StandardDto.Divisions), Use = nameof(MapDivisions))]
	[MapPropertyFromSource(nameof(StandardDto.Shift), Use = nameof(MapShift))]
	private partial StandardDto Create(Standard source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Standard source, StandardDto destination);

	private static List<global::ShikshaMitra.TenantSettings.AcademicSetups.Divisions.DivisionDto> MapDivisions(Standard src) =>
		((src.Divisions ?? new List<Division>()).OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id))?.Select(new DivisionToDivisionDtoMapper().Map).ToList() ?? [];

	private static ShiftManagementDto MapShift(Standard source) =>
		(source.Shift) is { } value ? new ShiftManagementToShiftManagementDtoMapper().Map(value) : default!;
}

public sealed class CreateUpdateStandardDtoToStandardMapper : MapperBase<CreateUpdateStandardDto, Standard>
{
	public override Standard Map(CreateUpdateStandardDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateStandardDto source, Standard destination)
	{
		SetName(destination, source.Name);
		SetAgeLowerLimit(destination, source.AgeLowerLimit);
		SetShiftId(destination, source.ShiftId);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Name")]
	private static extern void SetName(global::ShikshaMitra.TenantSettings.Standards.Standard destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_AgeLowerLimit")]
	private static extern void SetAgeLowerLimit(global::ShikshaMitra.TenantSettings.Standards.Standard destination, int value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ShiftId")]
	private static extern void SetShiftId(global::ShikshaMitra.TenantSettings.Standards.Standard destination, Guid? value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern Standard CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class DivisionToDivisionDtoMapper : MapperBase<Division, DivisionDto>
{
	public override DivisionDto Map(Division source) => Create(source);

	[MapPropertyFromSource(nameof(DivisionDto.RoomId), Use = nameof(MapRoomId))]
	[MapperIgnoreTarget(nameof(DivisionDto.HeadCount))]
	[MapperIgnoreTarget(nameof(DivisionDto.CurrentStudentCount))]
	[MapperIgnoreTarget(nameof(DivisionDto.AvailableSeats))]
	[MapperIgnoreTarget(nameof(DivisionDto.MaleCount))]
	[MapperIgnoreTarget(nameof(DivisionDto.FemaleCount))]
	private partial DivisionDto Create(Division source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(Division source, DivisionDto destination);

	private static string? MapRoomId(Division src) =>
		src.RoomId.HasValue ? src.RoomId.Value.ToString() : src.RoomNumber;
}

public sealed class CreateUpdateDivisionDtoToDivisionMapper : MapperBase<CreateUpdateDivisionDto, Division>
{
	public override Division Map(CreateUpdateDivisionDto source)
	{
		var destination = CreateDestination();
		Map(source, destination);
		return destination;
	}

	public override void Map(CreateUpdateDivisionDto source, Division destination)
	{
		SetName(destination, source.Name);
		SetStrength(destination, source.Strength);
		SetRoomNumber(destination, source.RoomNumber);
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Name")]
	private static extern void SetName(global::ShikshaMitra.TenantSettings.Divisions.Division destination, string value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Strength")]
	private static extern void SetStrength(global::ShikshaMitra.TenantSettings.Divisions.Division destination, int value);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_RoomNumber")]
	private static extern void SetRoomNumber(global::ShikshaMitra.TenantSettings.Divisions.Division destination, string? value);

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern Division CreateDestination();
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class ShiftManagementToShiftManagementDtoMapper : MapperBase<ShiftManagement, ShiftManagementDto>
{
	public override ShiftManagementDto Map(ShiftManagement source) => Create(source);

	[MapperIgnoreTarget(nameof(ShiftManagementDto.LastModificationTime))]
	[MapperIgnoreTarget(nameof(ShiftManagementDto.LastModifierId))]
	[MapperIgnoreTarget(nameof(ShiftManagementDto.CreationTime))]
	[MapperIgnoreTarget(nameof(ShiftManagementDto.CreatorId))]
	private partial ShiftManagementDto Create(ShiftManagement source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(ShiftManagement source, ShiftManagementDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class CreateUpdateShiftManagementDtoToShiftManagementMapper : MapperBase<CreateUpdateShiftManagementDto, ShiftManagement>
{
	public override ShiftManagement Map(CreateUpdateShiftManagementDto source) => Create(source);

	[MapperIgnoreTarget(nameof(ShiftManagement.TenantId))]
	[MapperIgnoreTarget(nameof(ShiftManagement.ExtraProperties))]
	[MapperIgnoreTarget(nameof(ShiftManagement.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(ShiftManagement.Id))]
	private partial ShiftManagement Create(CreateUpdateShiftManagementDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(CreateUpdateShiftManagementDto source, ShiftManagement destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class CreateBuildingDtoToBuildingMapper : MapperBase<CreateBuildingDto, Building>
{
	public override Building Map(CreateBuildingDto source) => Create(source);

	[MapPropertyFromSource(nameof(Building.Floors), Use = nameof(MapFloors))]
	[MapperIgnoreTarget(nameof(Building.TenantId))]
	[MapperIgnoreTarget(nameof(Building.LastModificationTime))]
	[MapperIgnoreTarget(nameof(Building.LastModifierId))]
	[MapperIgnoreTarget(nameof(Building.CreationTime))]
	[MapperIgnoreTarget(nameof(Building.CreatorId))]
	[MapperIgnoreTarget(nameof(Building.ExtraProperties))]
	[MapperIgnoreTarget(nameof(Building.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(Building.Id))]
	private partial Building Create(CreateBuildingDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(CreateBuildingDto source, Building destination);

	private static ICollection<global::ShikshaMitra.TenantSettings.RoomsManagement.Buildings.Floor> MapFloors(CreateBuildingDto source) =>
		(source.Floors)?.Select(new CreateFloorDtoToFloorMapper().Map).ToList() ?? [];
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class UpdateBuildingDtoToBuildingMapper : MapperBase<UpdateBuildingDto, Building>
{
	public override Building Map(UpdateBuildingDto source) => Create(source);

	[MapperIgnoreTarget(nameof(Building.TenantId))]
	[MapperIgnoreTarget(nameof(Building.Floors))]
	[MapperIgnoreTarget(nameof(Building.LastModificationTime))]
	[MapperIgnoreTarget(nameof(Building.LastModifierId))]
	[MapperIgnoreTarget(nameof(Building.CreationTime))]
	[MapperIgnoreTarget(nameof(Building.CreatorId))]
	[MapperIgnoreTarget(nameof(Building.ExtraProperties))]
	[MapperIgnoreTarget(nameof(Building.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(Building.Id))]
	private partial Building Create(UpdateBuildingDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(UpdateBuildingDto source, Building destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class CreateFloorDtoToFloorMapper : MapperBase<CreateFloorDto, Floor>
{
	public override Floor Map(CreateFloorDto source) => Create(source);

	[MapperIgnoreTarget(nameof(Floor.BuildingId))]
	[MapperIgnoreTarget(nameof(Floor.Building))]
	[MapperIgnoreTarget(nameof(Floor.Id))]
	private partial Floor Create(CreateFloorDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(CreateFloorDto source, Floor destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class UpdateFloorDtoToFloorMapper : MapperBase<UpdateFloorDto, Floor>
{
	public override Floor Map(UpdateFloorDto source)
	{
		var destination = Create(source);
		EntityHelper.TrySetId(destination, () => source.Id);
		return destination;
	}

	[MapperIgnoreTarget(nameof(Floor.BuildingId))]
	[MapperIgnoreTarget(nameof(Floor.Building))]
	[MapperIgnoreTarget(nameof(Floor.Id))]
	private partial Floor Create(UpdateFloorDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	private partial void MapWritableMembers(UpdateFloorDto source, Floor destination);

	public override void Map(UpdateFloorDto source, Floor destination)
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
public partial class RoomTypeToRoomTypeDtoMapper : MapperBase<RoomType, RoomTypeDto>
{
	public override partial RoomTypeDto Map(RoomType source);

	public override partial void Map(RoomType source, RoomTypeDto destination);
}

[Mapper(
	RequiredMappingStrategy = RequiredMappingStrategy.None,
	PropertyNameMappingStrategy = PropertyNameMappingStrategy.CaseInsensitive,
	ThrowOnPropertyMappingNullMismatch = false,
	AutoUserMappings = false)]
public partial class CreateUpdateRoomTypeDtoToRoomTypeMapper : MapperBase<CreateUpdateRoomTypeDto, RoomType>
{
	public override RoomType Map(CreateUpdateRoomTypeDto source) => Create(source);

	[MapperIgnoreTarget(nameof(RoomType.TenantId))]
	[MapperIgnoreTarget(nameof(RoomType.LastModificationTime))]
	[MapperIgnoreTarget(nameof(RoomType.LastModifierId))]
	[MapperIgnoreTarget(nameof(RoomType.CreationTime))]
	[MapperIgnoreTarget(nameof(RoomType.CreatorId))]
	[MapperIgnoreTarget(nameof(RoomType.ExtraProperties))]
	[MapperIgnoreTarget(nameof(RoomType.ConcurrencyStamp))]
	[MapperIgnoreTarget(nameof(RoomType.Id))]
	private partial RoomType Create(CreateUpdateRoomTypeDto source);

	[IncludeMappingConfiguration(nameof(Create))]
	public override partial void Map(CreateUpdateRoomTypeDto source, RoomType destination);
}
