using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Users;
using Volo.Abp.Data;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Timetable.RoomAvailability;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View)]
public partial class RoomAvailabilityAppService : ApplicationService, IRoomAvailabilityAppService
{
    private const string ManagePermission = ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.Add;
    private readonly IRepository<Room, Guid> _roomRepository;
    private readonly IRepository<RoomReservation, Guid> _reservationRepository;
    private readonly IRepository<RoomRecurringConfig, Guid> _recurringConfigRepository;
    private readonly IRepository<RoomMaintenanceBlock, Guid> _maintenanceRepository;
    private readonly IRepository<RoomAuditLog, Guid> _auditLogRepository;
    private readonly IRepository<TenantSettings.RoomsManagement.Buildings.Building, Guid> _buildingRepository;
    private readonly IRepository<TenantSettings.RoomsManagement.Buildings.Floor, Guid> _floorRepository;
    private readonly IRepository<TenantSettings.RoomsManagement.RoomTypes.RoomType, Guid> _roomTypeRepository;
    private readonly RoomConflictService _conflictService;
    private readonly RoomRecommendationService _recommendationService;
    private readonly IRepository<Employee, Guid> _employeeRepository;
    private readonly IUserScopeAccessService _userScopeAccessService;
    private readonly IClassTeacherAccessService _classTeacherAccessService;

    public RoomAvailabilityAppService(
        IRepository<Room, Guid> roomRepository,
        IRepository<RoomReservation, Guid> reservationRepository,
        IRepository<RoomRecurringConfig, Guid> recurringConfigRepository,
        IRepository<RoomMaintenanceBlock, Guid> maintenanceRepository,
        IRepository<RoomAuditLog, Guid> auditLogRepository,
        IRepository<TenantSettings.RoomsManagement.Buildings.Building, Guid> buildingRepository,
        IRepository<TenantSettings.RoomsManagement.Buildings.Floor, Guid> floorRepository,
        IRepository<TenantSettings.RoomsManagement.RoomTypes.RoomType, Guid> roomTypeRepository,
        RoomConflictService conflictService,
        RoomRecommendationService recommendationService,
        IRepository<Employee, Guid> employeeRepository,
        IUserScopeAccessService userScopeAccessService,
        IClassTeacherAccessService classTeacherAccessService)
    {
        _roomRepository = roomRepository;
        _reservationRepository = reservationRepository;
        _recurringConfigRepository = recurringConfigRepository;
        _maintenanceRepository = maintenanceRepository;
        _auditLogRepository = auditLogRepository;
        _buildingRepository = buildingRepository;
        _floorRepository = floorRepository;
        _roomTypeRepository = roomTypeRepository;
        _conflictService = conflictService;
        _recommendationService = recommendationService;
        _employeeRepository = employeeRepository;
        _userScopeAccessService = userScopeAccessService;
        _classTeacherAccessService = classTeacherAccessService;
    }

    public async Task<List<RoomAvailabilityDto>> GetAvailabilityAsync(RoomAvailabilityFilterDto input)
    {
        var roomQuery = await _roomRepository.GetQueryableAsync();
        if (input.BuildingId.HasValue) roomQuery = roomQuery.Where(room => room.BuildingId == input.BuildingId.Value);
        if (input.FloorId.HasValue) roomQuery = roomQuery.Where(room => room.FloorId == input.FloorId.Value);
        if (input.RoomTypeId.HasValue) roomQuery = roomQuery.Where(room => room.RoomTypeId == input.RoomTypeId.Value);
        if (input.MinimumCapacity.HasValue && input.MinimumCapacity.Value > 0)
            roomQuery = roomQuery.Where(room => room.Capacity >= input.MinimumCapacity.Value);
        var buildings = await _buildingRepository.GetQueryableAsync();
        var floors = await _floorRepository.GetQueryableAsync();
        var types = await _roomTypeRepository.GetQueryableAsync();
        var candidates = await AsyncExecuter.ToListAsync(from room in roomQuery
            join building in buildings on room.BuildingId equals building.Id into buildingRows
            from building in buildingRows.DefaultIfEmpty()
            join floor in floors on room.FloorId equals floor.Id into floorRows
            from floor in floorRows.DefaultIfEmpty()
            join type in types on room.RoomTypeId equals type.Id into typeRows
            from type in typeRows.DefaultIfEmpty()
            select new RoomMasterRow
            {
                Id = room.Id, RoomName = room.RoomName, CreationTime = room.CreationTime,
                Capacity = room.Capacity, Features = room.Features,
                BuildingName = building == null ? null : building.BuildingName,
                FloorName = floor == null ? null : floor.FloorName,
                TypeName = type == null ? null : type.RoomTypeName
            });
        var search = input.Search?.Trim();
        var rooms = candidates.Where(room => string.IsNullOrWhiteSpace(search) ||
            ContainsIgnoreCase(room.RoomName, search) || ContainsIgnoreCase(room.BuildingName, search) ||
            ContainsIgnoreCase(room.FloorName, search) || ContainsIgnoreCase(room.TypeName, search) ||
            room.Features?.Any(feature => ContainsIgnoreCase(feature, search)) == true)
            .OrderByDescending(room => room.CreationTime).ThenBy(room => room.RoomName).ToList();
        var result = new List<RoomAvailabilityDto>();

        var timeStart = input.StartTime ?? new TimeSpan(8, 0, 0);
        var timeEnd = input.EndTime ?? new TimeSpan(16, 0, 0);
        var roomSnapshots = rooms.Select(room => new RoomConflictRoom(room.Id, room.RoomName)).ToList();
        var availability = input.WeeklyTimetableDay.HasValue
            ? await _conflictService.CheckWeeklyRoomSnapshotsAsync(roomSnapshots, input.WeeklyTimetableDay.Value,
                timeStart, timeEnd, input.StandardId, input.DivisionId)
            : await _conflictService.CheckRoomSnapshotsAsync(roomSnapshots, input.Date,
                timeStart, timeEnd, input.StandardId, input.DivisionId, input.AcademicMediumId);

        foreach (var room in rooms)
        {
            var conflictCheck = availability[room.Id];

            var status = "available";
            string? occupiedBy = null;
            string? reason = null;

            if (conflictCheck.OverallSeverity == "critical")
            {
                var block = conflictCheck.Conflicts.FirstOrDefault();
                reason = block?.Message;
                status = block?.Type == "maintenanceCheck" ? "maintenance" : "occupied";
                occupiedBy = block?.Message;
            }

            var buildingName = room.BuildingName ?? "Main Building";
            var floorName = room.FloorName ?? "First Floor";
            var typeName = room.TypeName ?? "Classroom";

            var dto = new RoomAvailabilityDto
            {
                RoomId = room.Id,
                RoomName = room.RoomName,
                BuildingName = buildingName,
                FloorName = floorName,
                Type = typeName,
                Capacity = room.Capacity,
                Facilities = room.Features ?? new List<string>(),
                Status = status,
                OccupiedBy = occupiedBy,
                ConflictReason = reason,
                ConflictSeverity = conflictCheck.OverallSeverity,
                Source = ResolveAvailabilitySource(conflictCheck.Conflicts.FirstOrDefault()),
                NextAvailableAt = ResolveNextAvailableAt(conflictCheck.Conflicts.FirstOrDefault())
            };

            result.Add(dto);
        }

        return input.IncludeOccupied
            ? result
            : result.Where(r => r.Status == "available").ToList();
    }

    private static bool ContainsIgnoreCase(string? value, string search) =>
        value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;

    public async Task<ConflictCheckResultDto> CheckConflictsAsync(CheckConflictRequestDto input)
    {
        var result = await _conflictService.CheckConflictsAsync(
            input.RoomId,
            input.Date,
            input.StartTime,
            input.EndTime,
            null,
            input.TeacherId,
            input.StandardId,
            input.DivisionId,
            input.AcademicMediumId
        );

        return ObjectMapper.Map<ConflictCheckResult, ConflictCheckResultDto>(result);
    }

    public async Task<List<SuggestedRoomDto>> SuggestRoomsAsync(SuggestedRoomRequestDto input)
    {
        var result = await _recommendationService.SuggestRoomsAsync(
            input.Date,
            input.StartTime,
            input.EndTime,
            input.RequiredCapacity,
            input.RequiredFacilities,
            input.PreferredBuildingId,
            input.StandardId,
            input.Page,
            input.Limit,
            input.AcademicMediumId
        );

        var suggestions = ObjectMapper.Map<List<SuggestedRoom>, List<SuggestedRoomDto>>(result);
        if (suggestions.Count == 0)
        {
            return suggestions;
        }

        var roomIds = suggestions.Select(suggestion => suggestion.RoomId).Distinct().ToArray();
        var buildingIds = suggestions.Select(suggestion => suggestion.BuildingId).Distinct().ToArray();
        var floorIds = suggestions.Select(suggestion => suggestion.FloorId).Distinct().ToArray();
        var rooms = await AsyncExecuter.ToListAsync((await _roomRepository.GetQueryableAsync())
            .Where(room => Enumerable.Contains(roomIds, room.Id))
            .Select(room => new { room.Id, room.RoomTypeId }));
        var roomTypeIds = rooms.Select(room => room.RoomTypeId).Distinct().ToArray();
        var buildings = await AsyncExecuter.ToListAsync((await _buildingRepository.GetQueryableAsync())
            .Where(building => Enumerable.Contains(buildingIds, building.Id))
            .Select(building => new { building.Id, building.BuildingName }));
        var floors = await AsyncExecuter.ToListAsync((await _floorRepository.GetQueryableAsync())
            .Where(floor => Enumerable.Contains(floorIds, floor.Id))
            .Select(floor => new { floor.Id, floor.FloorName }));
        var roomTypes = await AsyncExecuter.ToListAsync((await _roomTypeRepository.GetQueryableAsync())
            .Where(roomType => Enumerable.Contains(roomTypeIds, roomType.Id))
            .Select(roomType => new { roomType.Id, roomType.RoomTypeName }));

        var roomLookup = rooms.ToDictionary(room => room.Id);
        var buildingLookup = buildings.ToDictionary(building => building.Id, building => building.BuildingName);
        var floorLookup = floors.ToDictionary(floor => floor.Id, floor => floor.FloorName);
        var roomTypeLookup = roomTypes.ToDictionary(roomType => roomType.Id, roomType => roomType.RoomTypeName);

        foreach (var suggestion in suggestions)
        {
            suggestion.BuildingName = buildingLookup.GetValueOrDefault(suggestion.BuildingId, string.Empty);
            suggestion.FloorName = floorLookup.GetValueOrDefault(suggestion.FloorId, string.Empty);

            if (roomLookup.TryGetValue(suggestion.RoomId, out var room))
            {
                suggestion.Type = roomTypeLookup.GetValueOrDefault(room.RoomTypeId, string.Empty);
            }
        }

        return suggestions;
    }
}
