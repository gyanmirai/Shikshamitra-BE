using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.AcademicSetups.Formatting;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using ShikshaMitra.TenantSettings.SchoolDocuments;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.TenantSettings.Formatting;

public class InstituteExistingFieldFormatter(
	IRepository<Building, Guid> buildings,
	IRepository<RoomType, Guid> roomTypes,
	IRepository<Room, Guid> rooms,
	IRepository<RoomFeature, Guid> features,
	IRepository<Division, Guid> divisions,
	IRepository<ShiftManagement, Guid> shifts,
	IRepository<SchoolDocument, Guid> documents) : DomainService
{
	public Task ApplyAsync(string scope, IReadOnlyDictionary<string, AcademicTextCase> rules) => scope switch
	{
		"buildings" => ApplyBuildingsAsync(rules),
		"roomTypes" => ApplyRoomTypesAsync(rules),
		"rooms" => ApplyRoomsAsync(rules),
		"shifts" => ApplyShiftsAsync(rules),
		"schoolDocuments" => ApplyDocumentsAsync(rules),
		_ => throw new ArgumentOutOfRangeException(nameof(scope))
	};

	private async Task ApplyBuildingsAsync(IReadOnlyDictionary<string, AcademicTextCase> rules)
	{
		var tenantId = CurrentTenant.GetId();
		var query = rules["floorName"] == AcademicTextCase.Default
			? await buildings.GetQueryableAsync()
			: await buildings.WithDetailsAsync(x => x.Floors);
		foreach (var building in await AsyncExecuter.ToListAsync(query.Where(x => x.TenantId == tenantId)))
		{
			if (rules["buildingName"] != AcademicTextCase.Default)
				building.BuildingName = InstituteFieldFormattingCatalog.Required(rules, "buildingName", building.BuildingName, BuildingConsts.MaxNameLength);
			if (rules["description"] != AcademicTextCase.Default)
				building.Description = InstituteFieldFormattingCatalog.Optional(rules, "description", building.Description, BuildingConsts.MaxDescriptionLength);
			if (rules["floorName"] == AcademicTextCase.Default) continue;
			foreach (var floor in building.Floors)
				floor.FloorName = InstituteFieldFormattingCatalog.Required(rules, "floorName", floor.FloorName, FloorConsts.MaxFloorNameLength);
		}
	}

	private async Task ApplyRoomTypesAsync(IReadOnlyDictionary<string, AcademicTextCase> rules)
	{
		var tenantId = CurrentTenant.GetId();
		foreach (var type in await roomTypes.GetListAsync(x => x.TenantId == tenantId))
		{
			if (rules["roomTypeName"] != AcademicTextCase.Default)
				type.RoomTypeName = InstituteFieldFormattingCatalog.Required(rules, "roomTypeName", type.RoomTypeName, RoomTypeConsts.MaxRoomTypeLength);
			if (rules["shortName"] != AcademicTextCase.Default)
				type.ShortName = InstituteFieldFormattingCatalog.Required(rules, "shortName", type.ShortName, RoomTypeConsts.MaxShortNameLength);
		}
	}

	private async Task ApplyRoomsAsync(IReadOnlyDictionary<string, AcademicTextCase> rules)
	{
		var tenantId = CurrentTenant.GetId();
		var records = await rooms.GetListAsync(x => x.TenantId == tenantId);
		if (rules["roomName"] != AcademicTextCase.Default) await ApplyRoomNamesAsync(records, rules["roomName"]);
		if (rules["featureName"] != AcademicTextCase.Default) await ApplyFeaturesAsync(records, rules["featureName"]);
	}

	private async Task ApplyRoomNamesAsync(List<Room> records, AcademicTextCase mode)
	{
		var changes = ExistingFieldFormatting.PlanNames(records, _ => Guid.Empty, room => room.RoomName,
			name => ExistingFieldFormatting.Required(name, mode, "room name/no.", RoomConsts.MaxRoomNameLength), "room name/no.");
		if (changes.Length == 0) return;

		var renamed = changes.ToLookup(change => ExistingFieldFormatting.NameKey(change.Before));
		var tenantId = CurrentTenant.GetId();
		foreach (var division in await divisions.GetListAsync(x => x.TenantId == tenantId && x.RoomNumber != ""))
		{
			if (string.IsNullOrWhiteSpace(division.RoomNumber) || Guid.TryParse(division.RoomNumber, out _)) continue;
			var matching = renamed[ExistingFieldFormatting.NameKey(division.RoomNumber)];
			var match = division.RoomId is { } roomId
				? matching.FirstOrDefault(change => change.Record.Id == roomId)
				: matching.FirstOrDefault();
			if (match.Record != null) division.AssignRoom(match.After, division.RoomId);
		}
		foreach (var change in changes) change.Record.RoomName = change.After;
	}

	private async Task ApplyFeaturesAsync(List<Room> records, AcademicTextCase mode)
	{
		var tenantId = CurrentTenant.GetId();
		var catalogue = await features.GetListAsync(x => x.TenantId == tenantId);
		string Format(string name) => ExistingFieldFormatting.Required(name, mode, "room feature name", RoomFeature.MaxNameLength);
		var changes = ExistingFieldFormatting.PlanNames(catalogue, _ => Guid.Empty, x => x.Name, Format, "room feature name");
		var names = changes.ToDictionary(x => x.Record.NormalizedName, x => x.After, StringComparer.Ordinal);
		foreach (var room in records)
		{
			if (room.Features == null || room.Features.Count == 0) continue;
			var updated = room.Features.Select(name => names.GetValueOrDefault(ExistingFieldFormatting.NameKey(name)) ?? Format(name)).ToList();
			if (!room.Features.SequenceEqual(updated, StringComparer.Ordinal)) room.Features = updated;
		}
		foreach (var change in changes) change.Record.SetName(change.After);
	}

	private async Task ApplyShiftsAsync(IReadOnlyDictionary<string, AcademicTextCase> rules)
	{
		var tenantId = CurrentTenant.GetId();
		foreach (var shift in await shifts.GetListAsync(x => x.TenantId == tenantId))
			shift.ShiftName = InstituteFieldFormattingCatalog.Required(rules, "shiftName", shift.ShiftName);
	}

	private async Task ApplyDocumentsAsync(IReadOnlyDictionary<string, AcademicTextCase> rules)
	{
		var tenantId = CurrentTenant.GetId();
		foreach (var document in await documents.GetListAsync(x => x.TenantId == tenantId))
		{
			var name = rules["name"] == AcademicTextCase.Default ? document.Name
				: InstituteFieldFormattingCatalog.Required(rules, "name", document.Name, SchoolDocumentConsts.MaxNameLength);
			var notes = rules["notes"] == AcademicTextCase.Default ? document.Notes
				: InstituteFieldFormattingCatalog.Optional(rules, "notes", document.Notes, SchoolDocumentConsts.MaxNotesLength);
			if (name != document.Name || notes != document.Notes)
				document.UpdateDetails(name, document.Category, notes, document.ConcurrencyStamp);
		}
	}
}
