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

    [UnitOfWork(true)]
    [Authorize(ManagePermission)]
    public Task<RoomReservationDto> CreateReservationAsync(CreateRoomReservationDto input) =>
        CreateReservationCoreAsync(input);

    private async Task<RoomReservationDto> CreateReservationCoreAsync(CreateRoomReservationDto input,
        IReadOnlyCollection<RoomConflictAcademicScope>? calendarScopes = null)
    {
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>().AcquireAsync(CurrentTenant.Id,
            new[] { input.RoomId, input.TeacherId.GetValueOrDefault() });
        var dates = input.IsRecurring && input.RecurringConfig != null
            ? GenerateRecurringDates(input.Date, input.RecurringConfig) : new List<DateTime>();
        var mainWindow = new RoomConflictWindow(input.RoomId, input.Date, input.StartTime, input.EndTime,
            null, input.TeacherId, input.StandardId, input.DivisionId, input.AcademicMediumId);
        var series = input.IsRecurring && input.RecurringConfig != null
            ? await _conflictService.CreateSessionAsync(dates.Select(date => mainWindow with { Date = date }).Prepend(mainWindow).ToList())
            : null;
        if (calendarScopes == null)
        {
            var conflicts = series != null ? await series.CheckAsync(mainWindow) : await _conflictService.CheckConflictsAsync(
                input.RoomId, input.Date, input.StartTime, input.EndTime, null, input.TeacherId, input.StandardId, input.DivisionId,
                input.AcademicMediumId);
            EnsureNoCriticalConflicts(conflicts, "Cannot complete booking");
        }
        else
        {
            foreach (var scope in calendarScopes)
                EnsureNoCriticalConflicts(await _conflictService.CheckScopedConflictsAsync(scope, input.RoomId, input.Date,
                    input.StartTime, input.EndTime, teacherId: input.TeacherId, enforceAcademicCalendar: false), "Cannot complete booking");
        }

        var isAdmin = IsAdministrator();
        var approverId = CurrentUser.Id ?? Guid.Empty;

        Guid? configId = null;

        if (input.IsRecurring && input.RecurringConfig != null)
        {
            var config = new RoomRecurringConfig(
                GuidGenerator.Create(),
                CurrentTenant.Id,
                input.RecurringConfig.RepeatType,
                input.RecurringConfig.UntilDate,
                input.RecurringConfig.RepeatDays != null ? JsonSerializer.Serialize(input.RecurringConfig.RepeatDays) : null,
                null,
                input.RecurringConfig.ExcludeHolidays,
                false,
                input.RecurringConfig.SkipConflictDates
            );
            await _recurringConfigRepository.InsertAsync(config);
            configId = config.Id;

            var children = new List<RoomReservation>();
            foreach (var date in dates)
            {
                var stepConflict = await series!.CheckAsync(mainWindow with { Date = date });

                if (stepConflict.OverallSeverity == "critical" && input.RecurringConfig.SkipConflictDates)
                {
                    continue;
                }

                EnsureNoCriticalConflicts(stepConflict, $"Cannot create recurring booking for {date:yyyy-MM-dd}");

                var subReservation = new RoomReservation(
                    GuidGenerator.Create(), CurrentTenant.Id, input.RoomId, date,
                    input.StartTime, input.EndTime, input.Purpose, input.ReservationType,
                    input.TeacherId, input.StandardId, input.DivisionId, input.SubjectId,
                    input.ReservedFor, input.Remarks, false, configId
                );
                subReservation.SetProperty("CalendarMediumId", input.AcademicMediumId);

                if (isAdmin)
                {
                    subReservation.Approve(approverId, notify: false);
                }

                await EnsureCanAccessReservationAsync(subReservation, "room-reservation-create");
                children.Add(subReservation);
            }
            if (children.Count > 0) await _reservationRepository.InsertManyAsync(children);
        }

        var mainReservation = new RoomReservation(
            GuidGenerator.Create(), CurrentTenant.Id, input.RoomId, input.Date,
            input.StartTime, input.EndTime, input.Purpose, input.ReservationType,
            input.TeacherId, input.StandardId, input.DivisionId, input.SubjectId,
            input.ReservedFor, input.Remarks, input.IsRecurring, configId
        );
        mainReservation.SetProperty("CalendarMediumId", input.AcademicMediumId);

        if (isAdmin)
        {
            mainReservation.Approve(approverId);
        }
        else
        {
            mainReservation.RequestApprovalNotice();
        }

        await EnsureCanAccessReservationAsync(mainReservation, "room-reservation-create");
        await _reservationRepository.InsertAsync(mainReservation);

        var creationAuditLog = new RoomAuditLog(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            input.RoomId,
            mainReservation.Id,
            "Room Reserved",
            CurrentUser.Id ?? Guid.Empty,
            CurrentUser.UserName ?? "System",
            null,
            null,
            $"Room reserved for '{input.Purpose}'."
        );
        await _auditLogRepository.InsertAsync(creationAuditLog);

        return ObjectMapper.Map<RoomReservation, RoomReservationDto>(mainReservation);
    }

    private List<DateTime> GenerateRecurringDates(DateTime start, RecurringConfigDto config)
    {
        var dates = new List<DateTime>();
        var current = start;

        if (config.RepeatType == "daily")
        {
            while (current.AddDays(1) <= config.UntilDate)
            {
                current = current.AddDays(1);
                dates.Add(current);
            }
        }
        else if (config.RepeatType == "weekly" && config.RepeatDays != null)
        {
            while (current.AddDays(1) <= config.UntilDate)
            {
                current = current.AddDays(1);
                var abpDayOfWeekIndex = (int) current.DayOfWeek;
                if (config.RepeatDays.Contains(abpDayOfWeekIndex))
                {
                    dates.Add(current);
                }
            }
        }

        return dates;
    }

    public async Task<List<RoomReservationDto>> GetReservationsAsync(GetReservationsInputDto input)
    {
        var reservations = await _reservationRepository.GetListAsync(r =>
            !r.RecurringConfigId.HasValue || r.IsRecurring);
		var scope = await _userScopeAccessService.GetCurrentUserScopeAsync();
		var canAccessInstituteWideReservations = IsPrivilegedRoomOperator() || scope.IsAdmin || scope.HasAnyAccess;
		reservations = reservations
			.Where(reservation => IsInstituteWideReservation(reservation)
				? canAccessInstituteWideReservations
				: UserScopeQueryExtensions.HasAccessToEntity(reservation, scope))
			.ToList();

        if (input.CreatedDate.HasValue)
        {
            var date = input.CreatedDate.Value.Date;
            reservations = reservations.Where(r => r.CreationTime.Date == date).ToList();
        }

        var currentUserId = CurrentUser.GetId();
        var isAdmin = IsAdministrator();
        var isPrivilegedRoomOperator = IsPrivilegedRoomOperator();
        var visibleUserIds = await GetVisibleReservationUserIdsAsync(currentUserId);

        if (!isAdmin && !await HasClassTeacherAccessAsync())
        {
            reservations = reservations
                .Where(r => r.CreatorId.HasValue && visibleUserIds.Contains(r.CreatorId.Value))
                .ToList();
        }

        var dtos = ObjectMapper.Map<List<RoomReservation>, List<RoomReservationDto>>(reservations);

        // Enrich with room names and building names
        var roomIds = dtos.Select(d => d.RoomId).Distinct().ToList();
        if (roomIds.Count > 0)
        {
            var rooms = await _roomRepository.GetListAsync(r => roomIds.Contains(r.Id));
            var buildings = await _buildingRepository.GetListAsync();
            var buildingLookup = buildings.ToDictionary(b => b.Id, b => b.BuildingName);
            var roomLookup = rooms.ToDictionary(r => r.Id, r => (r.RoomName, r.BuildingId));
            foreach (var dto in dtos)
            {
                if (roomLookup.TryGetValue(dto.RoomId, out var roomInfo))
                {
                    dto.RoomName = roomInfo.RoomName;
                    dto.BuildingName = buildingLookup.TryGetValue(roomInfo.BuildingId, out var bName)
                        ? bName
                        : string.Empty;
                }
            }
        }

        // Enrich with requester name from creation audit logs
        var reservationIds = dtos.Select(d => d.Id).ToList();
        if (reservationIds.Count > 0)
        {
            var createLogs = await _auditLogRepository.GetListAsync(l =>
                l.ReservationId.HasValue &&
                reservationIds.Contains(l.ReservationId.Value) &&
                l.Action == "Room Reserved");
            var creatorByReservationId = createLogs
                .GroupBy(l => l.ReservationId!.Value)
                .ToDictionary(g => g.Key, g => g.First().UserName);
            foreach (var dto in dtos)
            {
                if (creatorByReservationId.TryGetValue(dto.Id, out var creatorName))
                {
                    dto.RequestedBy = creatorName;
                }
            }
        }

        foreach (var dto in dtos)
        {
            dto.CanReview = dto.Status == RoomReservationStatus.PendingApproval &&
                dto.CreatorId.HasValue &&
                CanReviewReservation(
                    dto.CreatorId.Value,
                    currentUserId,
                    isPrivilegedRoomOperator,
                    visibleUserIds);
        }

        var configIds = dtos.Where(d => d.RecurringConfigId.HasValue).Select(d => d.RecurringConfigId!.Value).Distinct().ToList();
        if (configIds.Any())
        {
            var configs = await _recurringConfigRepository.GetListAsync(c => configIds.Contains(c.Id));
            var configDict = configs.ToDictionary(c => c.Id, c => c.UntilDate);
            foreach (var dto in dtos)
            {
                if (dto.RecurringConfigId.HasValue && configDict.TryGetValue(dto.RecurringConfigId.Value, out var untilDate))
                {
                    dto.RecurringUntilDate = untilDate;
                }
            }
        }

        return dtos;
    }

    [UnitOfWork(true)]
    [Authorize(ManagePermission)]
    public async Task<RoomReservationDto> UpdateReservationAsync(Guid id, CreateRoomReservationDto input)
    {
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>().AcquireAsync(CurrentTenant.Id,
            new[] { input.RoomId, input.TeacherId.GetValueOrDefault() });
        var reservation = await _reservationRepository.GetAsync(id);
		await EnsureCanAccessReservationAsync(reservation, "room-reservation-update");
		await EnsureAssessmentOwnerAsync(id);

        var conflicts = await _conflictService.CheckConflictsAsync(
            input.RoomId, input.Date, input.StartTime, input.EndTime, id,
            input.TeacherId, input.StandardId, input.DivisionId, input.AcademicMediumId ?? ReservationCalendarMedium(reservation)
        );

        if (conflicts.OverallSeverity == "critical")
        {
            throw new Volo.Abp.UserFriendlyException("Cannot update booking: Critical conflicts detected.");
        }

        var oldValJson = JsonSerializer.Serialize(reservation);

        if (input.AcademicMediumId.HasValue) reservation.SetProperty("CalendarMediumId", input.AcademicMediumId);
        reservation.Update(
            input.RoomId,
            input.Date,
            input.StartTime,
            input.EndTime,
            input.Purpose,
            input.ReservationType,
            input.TeacherId,
            input.StandardId,
            input.DivisionId,
            input.SubjectId,
            input.ReservedFor,
            input.Remarks
        );
		await EnsureCanAccessReservationAsync(reservation, "room-reservation-update");

        await _reservationRepository.UpdateAsync(reservation);

        var newValJson = JsonSerializer.Serialize(reservation);

        // Log audit log
        var auditLog = new RoomAuditLog(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            input.RoomId,
            id,
            "Updated",
            CurrentUser.Id ?? Guid.Empty,
            CurrentUser.UserName ?? "System",
            oldValJson,
            newValJson,
            "Reservation updated via App Service."
        );
        await _auditLogRepository.InsertAsync(auditLog);

        return ObjectMapper.Map<RoomReservation, RoomReservationDto>(reservation);
    }

    [UnitOfWork(true)]
    [Authorize(ManagePermission)]
    public async Task CancelReservationAsync(Guid id, string reason)
    {
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>().AcquireAsync(CurrentTenant.Id, new[] { id });
        await EnsureAssessmentOwnerAsync(id);
        await CancelReservationCoreAsync(id, reason);
    }

    internal async Task CancelAssessmentReservationAsync(Guid id, Guid assessmentSessionId, string reason)
    {
        var session = await LazyServiceProvider.LazyGetRequiredService<AdmissionAssessmentSessionService>().GetAsync(assessmentSessionId);
        if (session.RoomReservationId != id) throw new Volo.Abp.BusinessException(AdmissionAssessmentErrorCodes.InvalidState, "The reservation does not belong to this assessment session.");
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>().AcquireAsync(CurrentTenant.Id, new[] { id, assessmentSessionId });
        await CancelReservationCoreAsync(id, reason);
    }

    internal async Task RenameAssessmentReservationAsync(Guid id, Guid assessmentSessionId, string name)
    {
        var session = await LazyServiceProvider.LazyGetRequiredService<AdmissionAssessmentSessionService>().GetAsync(assessmentSessionId);
        if (session.RoomReservationId != id) throw new Volo.Abp.BusinessException(AdmissionAssessmentErrorCodes.InvalidState, "The reservation does not belong to this assessment session.");
        var reservation = await _reservationRepository.GetAsync(id);
        await EnsureCanAccessReservationAsync(reservation, "assessment-room-metadata-update");
        var previous = JsonSerializer.Serialize(reservation);
        reservation.Update(reservation.RoomId, reservation.Date, reservation.StartTime, reservation.EndTime, name,
            reservation.ReservationType, reservation.TeacherId, reservation.StandardId, reservation.DivisionId, reservation.SubjectId, reservation.ReservedFor, reservation.Remarks);
        await _reservationRepository.UpdateAsync(reservation);
        await _auditLogRepository.InsertAsync(new RoomAuditLog(GuidGenerator.Create(), CurrentTenant.Id, reservation.RoomId,
            id, "Assessment metadata updated", CurrentUser.Id ?? Guid.Empty, CurrentUser.UserName ?? "System",
            previous, JsonSerializer.Serialize(reservation), "Assessment name changed; room approval remains valid."));
    }

    private async Task EnsureAssessmentOwnerAsync(Guid reservationId)
    {
        if (await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionAssessmentSession, Guid>>()
            .AnyAsync(session => session.RoomReservationId == reservationId && !session.IsCancelled))
            throw new Volo.Abp.BusinessException(AdmissionAssessmentErrorCodes.InvalidState, "Manage this room reservation from Admissions Assessments so applicant bookings stay consistent.");
    }

    private async Task CancelReservationCoreAsync(Guid id, string reason)
    {
        var reservation = await _reservationRepository.GetAsync(id);
		await EnsureCanAccessReservationAsync(reservation, "room-reservation-cancel");
        var oldValJson = JsonSerializer.Serialize(reservation);

        reservation.Cancel(CurrentUser.Id ?? Guid.Empty, reason);
        await _reservationRepository.UpdateAsync(reservation);

        if (reservation.IsRecurring && reservation.RecurringConfigId.HasValue)
        {
            var children = await _reservationRepository.GetListAsync(r =>
                r.RecurringConfigId == reservation.RecurringConfigId.Value &&
                !r.IsRecurring);
            foreach (var child in children)
            {
                child.Cancel(CurrentUser.Id ?? Guid.Empty, reason, notify: false);
                await _reservationRepository.UpdateAsync(child);
            }
        }

        var newValJson = JsonSerializer.Serialize(reservation);

        var auditLog = new RoomAuditLog(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            reservation.RoomId,
            id,
            "Cancelled",
            CurrentUser.Id ?? Guid.Empty,
            CurrentUser.UserName ?? "System",
            oldValJson,
            newValJson,
            $"Reservation cancelled: {reason}"
        );
        await _auditLogRepository.InsertAsync(auditLog);
    }

    private async Task EnsureUserIsAuthorizedApproverAsync(RoomReservation reservation)
    {
        var currentUserId = CurrentUser.GetId();
        var isPrivilegedRoomOperator = IsPrivilegedRoomOperator();
        var visibleUserIds = await GetVisibleReservationUserIdsAsync(currentUserId);
        var isAuthorized = isPrivilegedRoomOperator ||
            reservation.CreatorId.HasValue && CanReviewReservation(
                reservation.CreatorId.Value,
                currentUserId,
                isPrivilegedRoomOperator,
                visibleUserIds);

        if (!isAuthorized)
        {
            throw new Volo.Abp.Authorization.AbpAuthorizationException("You are not authorized to approve or reject room reservations.");
        }

        if (reservation.CreatorId.HasValue && reservation.CreatorId.Value == currentUserId)
        {
            throw new Volo.Abp.UserFriendlyException("Self-approval is not allowed. You cannot approve or reject your own room reservation requests.");
        }
    }

    private static bool CanReviewReservation(
        Guid creatorUserId,
        Guid currentUserId,
        bool isPrivilegedRoomOperator,
        IReadOnlySet<Guid> visibleUserIds) =>
        creatorUserId != currentUserId &&
        (isPrivilegedRoomOperator || visibleUserIds.Contains(creatorUserId));

    private bool IsAdministrator() => IsAdministrator(CurrentUser.Roles);

    private static bool IsAdministrator(IEnumerable<string> roles) => roles.Any(role =>
        string.Equals(role, "administrator", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase));

	private bool IsPrivilegedRoomOperator() => IsPrivilegedRoomOperator(CurrentUser.Roles);

	private static bool IsPrivilegedRoomOperator(IEnumerable<string> roles) =>
		IsAdministrator(roles) ||
		roles.Any(role =>
			string.Equals(role, "coordinator", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(role, "hod", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(role, "principal", StringComparison.OrdinalIgnoreCase));

	private async Task EnsureCanAccessReservationAsync(RoomReservation reservation, string operation)
	{
		var scope = await _userScopeAccessService.GetCurrentUserScopeAsync();
		if (IsInstituteWideReservation(reservation))
		{
			if (IsPrivilegedRoomOperator())
			{
				return;
			}

			_userScopeAccessService.EnsureHasAnyAccess(scope);
			return;
		}

		_userScopeAccessService.EnsureCanAccess(reservation, scope, operation: operation);
	}

	private static bool IsInstituteWideReservation(RoomReservation reservation) =>
		!reservation.StandardId.HasValue && !reservation.DivisionId.HasValue;

	private Task<bool> HasClassTeacherAccessAsync() =>
		CurrentUser.Id.HasValue
			? _classTeacherAccessService.HasAssignmentAsync(CurrentUser.Id.Value)
			: Task.FromResult(false);

    private async Task<HashSet<Guid>> GetVisibleReservationUserIdsAsync(Guid currentUserId)
    {
        var employees = await AsyncExecuter.ToListAsync((await _employeeRepository.GetQueryableAsync())
            .Select(employee => new { employee.Id, employee.UserId, employee.ReportingManagerId }));
        var currentEmployee = employees.FirstOrDefault(x => x.UserId == currentUserId);
        var visibleUserIds = new HashSet<Guid> { currentUserId };

        if (currentEmployee == null)
        {
            return visibleUserIds;
        }

        var visited = new HashSet<Guid>();
        var directReports = employees.ToLookup(employee => employee.ReportingManagerId);
        var queue = new Queue<Guid>();
        queue.Enqueue(currentEmployee.Id);

        while (queue.Count > 0)
        {
            var managerId = queue.Dequeue();
            if (!visited.Add(managerId))
            {
                continue;
            }

            foreach (var employee in directReports[managerId])
            {
                if (employee.UserId.HasValue)
                {
                    visibleUserIds.Add(employee.UserId.Value);
                }

                queue.Enqueue(employee.Id);
            }
        }

        return visibleUserIds;
    }

    [UnitOfWork(true)]
    [Authorize(ManagePermission)]
    public async Task ApproveReservationAsync(Guid id)
    {
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>().AcquireAsync(CurrentTenant.Id, new[] { id });
        var reservation = await _reservationRepository.GetAsync(id);
        await EnsureUserIsAuthorizedApproverAsync(reservation);
		await EnsureCanAccessReservationAsync(reservation, "room-reservation-approve");
        var oldValJson = JsonSerializer.Serialize(reservation);

        if (reservation.IsRecurring && reservation.RecurringConfigId.HasValue)
        {
            var children = await _reservationRepository.GetListAsync(r =>
                r.RecurringConfigId == reservation.RecurringConfigId.Value &&
                !r.IsRecurring);
            var windows = children.Prepend(reservation).Select(ReservationWindow).ToList();
            var session = await _conflictService.CreateSessionAsync(windows);
            EnsureNoCriticalConflicts(await session.CheckAsync(ReservationWindow(reservation)), "Cannot approve booking");
            reservation.Approve(CurrentUser.Id ?? Guid.Empty);
            foreach (var child in children)
            {
                EnsureNoCriticalConflicts(await session.CheckAsync(ReservationWindow(child)), "Cannot approve booking");
                child.Approve(CurrentUser.Id ?? Guid.Empty, notify: false);
            }
            await _reservationRepository.UpdateManyAsync(children.Prepend(reservation));
        }
        else
        {
            await EnsureReservationCanBeApprovedAsync(reservation);
            reservation.Approve(CurrentUser.Id ?? Guid.Empty);
            await _reservationRepository.UpdateAsync(reservation);
        }

        var newValJson = JsonSerializer.Serialize(reservation);

        var auditLog = new RoomAuditLog(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            reservation.RoomId,
            id,
            "Approved",
            CurrentUser.Id ?? Guid.Empty,
            CurrentUser.UserName ?? "System",
            oldValJson,
            newValJson,
            "Reservation approved."
        );
        await _auditLogRepository.InsertAsync(auditLog);
    }

    private async Task EnsureReservationCanBeApprovedAsync(RoomReservation reservation)
    {
        var calendarScopes = await LazyServiceProvider.LazyGetRequiredService<AdmissionAssessmentCalendarScopeService>()
            .GetForReservationAsync(reservation.Id);
        if (calendarScopes != null)
        {
            foreach (var scope in calendarScopes)
                EnsureNoCriticalConflicts(await _conflictService.CheckScopedConflictsAsync(scope, reservation.RoomId, reservation.Date,
                    reservation.StartTime, reservation.EndTime, reservation.Id, reservation.TeacherId, enforceAcademicCalendar: false), "Cannot approve booking");
            return;
        }
        var conflicts = await _conflictService.CheckConflictsAsync(
            reservation.RoomId,
            reservation.Date,
            reservation.StartTime,
            reservation.EndTime,
            reservation.Id,
            reservation.TeacherId,
            reservation.StandardId,
            reservation.DivisionId,
            ReservationCalendarMedium(reservation)
        );

        EnsureNoCriticalConflicts(conflicts, "Cannot approve booking");
    }

    private static RoomConflictWindow ReservationWindow(RoomReservation reservation) => new(reservation.RoomId,
        reservation.Date, reservation.StartTime, reservation.EndTime, reservation.Id, reservation.TeacherId,
        reservation.StandardId, reservation.DivisionId, ReservationCalendarMedium(reservation));

    internal static Guid? ReservationCalendarMedium(RoomReservation reservation) => reservation.GetCalendarMediumId();

    private static void EnsureNoCriticalConflicts(ConflictCheckResult conflicts, string action)
    {
        if (conflicts.OverallSeverity != "critical")
        {
            return;
        }

        var criticalMessages = conflicts.Conflicts
            .Where(conflict => conflict.Severity == "critical")
            .Select(conflict => conflict.Message)
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .Distinct()
            .ToList();

        var detail = criticalMessages.Count > 0
            ? string.Join(" ", criticalMessages)
            : "Critical conflicts detected.";

        throw new Volo.Abp.UserFriendlyException($"{action}: {detail}");
    }

    [Authorize(ManagePermission)]
    public async Task UpdateReservationStatusAsync(Guid id, UpdateRoomReservationStatusDto input)
    {
        var requestedStatus = (input.ApprovalStatus ?? input.Status)?.Trim();

        if (requestedStatus == null)
        {
            throw new Volo.Abp.UserFriendlyException("Reservation status is required.");
        }

        if (requestedStatus.Equals("rejected", StringComparison.OrdinalIgnoreCase) ||
            requestedStatus.Equals("reject", StringComparison.OrdinalIgnoreCase))
        {
            await RejectReservationAsync(id, input.Remarks ?? input.Reason ?? string.Empty);
            return;
        }

        if (requestedStatus.Equals("approved", StringComparison.OrdinalIgnoreCase) ||
            requestedStatus.Equals("approve", StringComparison.OrdinalIgnoreCase))
        {
            await ApproveReservationAsync(id);
            return;
        }

        throw new Volo.Abp.UserFriendlyException($"Unsupported reservation status '{requestedStatus}'.");
    }

    [Authorize(ManagePermission)]
    public async Task RejectReservationAsync(Guid id, string reason)
    {
        var normalizedReason = NormalizeRequiredReason(reason, "Rejection reason is required.");
        var reservation = await _reservationRepository.GetAsync(id);
        await EnsureUserIsAuthorizedApproverAsync(reservation);
		await EnsureCanAccessReservationAsync(reservation, "room-reservation-reject");
        var oldValJson = JsonSerializer.Serialize(reservation);

        reservation.Reject(CurrentUser.Id ?? Guid.Empty, normalizedReason);
        await _reservationRepository.UpdateAsync(reservation);

        if (reservation.IsRecurring && reservation.RecurringConfigId.HasValue)
        {
            var children = await _reservationRepository.GetListAsync(r =>
                r.RecurringConfigId == reservation.RecurringConfigId.Value &&
                !r.IsRecurring);
            foreach (var child in children)
            {
                child.Reject(CurrentUser.Id ?? Guid.Empty, normalizedReason, notify: false);
                await _reservationRepository.UpdateAsync(child);
            }
        }

        var newValJson = JsonSerializer.Serialize(reservation);

        var auditLog = new RoomAuditLog(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            reservation.RoomId,
            id,
            "Rejected",
            CurrentUser.Id ?? Guid.Empty,
            CurrentUser.UserName ?? "System",
            oldValJson,
            newValJson,
            $"Reservation rejected: {normalizedReason}"
        );
        await _auditLogRepository.InsertAsync(auditLog);
    }

    private static string NormalizeRequiredReason(string? reason, string errorMessage)
    {
        var normalizedReason = reason?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedReason))
        {
            throw new Volo.Abp.UserFriendlyException(errorMessage);
        }

        return normalizedReason.Length <= 500
            ? normalizedReason
            : normalizedReason[..500];
    }

    [Authorize(ManagePermission)]
    public async Task<RoomMaintenanceBlockDto> CreateMaintenanceBlockAsync(CreateMaintenanceBlockDto input)
    {
        var block = new RoomMaintenanceBlock(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            input.RoomId,
            input.Title,
            input.Reason,
            input.Severity,
            input.StartDateTime,
            input.EndDateTime,
            input.AssignedStaff,
            input.Remarks
        );

        await _maintenanceRepository.InsertAsync(block);

        var room = await _roomRepository.GetAsync(input.RoomId);
        var dto = ObjectMapper.Map<RoomMaintenanceBlock, RoomMaintenanceBlockDto>(block);
        dto.RoomName = room?.RoomName ?? "Unknown Room";
        return dto;
    }

    public async Task<List<RoomAuditLogDto>> GetAuditLogsAsync(Guid? roomId)
    {
        var logs = await _auditLogRepository.GetListAsync(l => !roomId.HasValue || l.RoomId == roomId.Value);
        var ordered = logs.OrderByDescending(l => l.Timestamp).ToList();
        var dtos = ObjectMapper.Map<List<RoomAuditLog>, List<RoomAuditLogDto>>(ordered);

        var roomIds = ordered.Select(l => l.RoomId).Distinct().ToList();
        var rooms = await _roomRepository.GetListAsync(r => roomIds.Contains(r.Id));
        var roomNamesById = rooms.ToDictionary(r => r.Id, r => r.RoomName);

        foreach (var dto in dtos)
        {
            dto.RoomName = roomNamesById.TryGetValue(dto.RoomId, out var name) ? name : "Unknown Room";
        }

        return dtos;
    }

    public async Task<List<RoomUsageReportDto>> GetUsageReportAsync()
    {
        var rooms = await _roomRepository.GetListAsync();
        var buildingNames = (await _buildingRepository.GetListAsync()).ToDictionary(building => building.Id, building => building.BuildingName);
        var typeNames = (await _roomTypeRepository.GetListAsync()).ToDictionary(type => type.Id, type => type.RoomTypeName);
        var reservations = await AsyncExecuter.ToListAsync((await _reservationRepository.GetQueryableAsync())
            .GroupBy(reservation => reservation.RoomId).Select(group => new
            {
                RoomId = group.Key,
                Count = group.Count(),
                Cancelled = group.Count(reservation => reservation.Status == RoomReservationStatus.Cancelled)
            }));
        var maintenance = await AsyncExecuter.ToListAsync((await _maintenanceRepository.GetQueryableAsync())
            .GroupBy(block => block.RoomId).Select(group => new { RoomId = group.Key, Count = group.Count() }));
        var reservationsByRoom = reservations.ToDictionary(row => row.RoomId);
        var maintenanceByRoom = maintenance.ToDictionary(row => row.RoomId, row => row.Count);

        var reports = new List<RoomUsageReportDto>();

        foreach (var room in rooms)
        {
            var reservationCounts = reservationsByRoom.GetValueOrDefault(room.Id);

            reports.Add(new RoomUsageReportDto
            {
                RoomId = room.Id,
                RoomName = room.RoomName,
                BuildingName = buildingNames.GetValueOrDefault(room.BuildingId, string.Empty),
                Type = typeNames.GetValueOrDefault(room.RoomTypeId, string.Empty),
                Capacity = room.Capacity,
                ReservationCount = reservationCounts?.Count ?? 0,
                MaintenanceCount = maintenanceByRoom.GetValueOrDefault(room.Id),
                CancellationCount = reservationCounts?.Cancelled ?? 0
            });
        }

        return reports;
    }

    public async Task<RoomScheduleDto> GetRoomScheduleAsync(Guid roomId, DateTime date, Guid? academicMediumId = null)
    {
        var room = await _roomRepository.GetAsync(roomId);
        var reservations = await _reservationRepository.GetListAsync(r =>
            r.RoomId == roomId &&
            r.Date == date.Date &&
            (r.Status == RoomReservationStatus.Approved || r.Status == RoomReservationStatus.Active || r.Status == RoomReservationStatus.CheckedIn || r.Status == RoomReservationStatus.PendingApproval));

        var schedule = new RoomScheduleDto
        {
            RoomId = roomId,
            RoomName = room?.RoomName ?? "Unknown Room",
            Date = date
        };

        var slotsConfig = new[]
        {
            new { Period = "P1", Time = "06:00 AM - 07:00 AM", Start = new TimeSpan(6,0,0), End = new TimeSpan(7,0,0) },
            new { Period = "P2", Time = "07:00 AM - 08:00 AM", Start = new TimeSpan(7,0,0), End = new TimeSpan(8,0,0) },
            new { Period = "P3", Time = "08:00 AM - 09:00 AM", Start = new TimeSpan(8,0,0), End = new TimeSpan(9,0,0) },
            new { Period = "P4", Time = "09:00 AM - 10:00 AM", Start = new TimeSpan(9,0,0), End = new TimeSpan(10,0,0) },
            new { Period = "P5", Time = "10:00 AM - 11:00 AM", Start = new TimeSpan(10,0,0), End = new TimeSpan(11,0,0) },
            new { Period = "P6", Time = "11:00 AM - 12:00 PM", Start = new TimeSpan(11,0,0), End = new TimeSpan(12,0,0) },
            new { Period = "P7", Time = "12:00 PM - 01:00 PM", Start = new TimeSpan(12,0,0), End = new TimeSpan(13,0,0) },
            new { Period = "P8", Time = "01:00 PM - 02:00 PM", Start = new TimeSpan(13,0,0), End = new TimeSpan(14,0,0) },
            new { Period = "P9", Time = "02:00 PM - 03:00 PM", Start = new TimeSpan(14,0,0), End = new TimeSpan(15,0,0) },
            new { Period = "P10", Time = "03:00 PM - 04:00 PM", Start = new TimeSpan(15,0,0), End = new TimeSpan(16,0,0) },
            new { Period = "P11", Time = "04:00 PM - 05:00 PM", Start = new TimeSpan(16,0,0), End = new TimeSpan(17,0,0) },
            new { Period = "P12", Time = "05:00 PM - 06:00 PM", Start = new TimeSpan(17,0,0), End = new TimeSpan(18,0,0) },
            new { Period = "P13", Time = "06:00 PM - 07:00 PM", Start = new TimeSpan(18,0,0), End = new TimeSpan(19,0,0) },
            new { Period = "P14", Time = "07:00 PM - 08:00 PM", Start = new TimeSpan(19,0,0), End = new TimeSpan(20,0,0) },
            new { Period = "P15", Time = "08:00 PM - 09:00 PM", Start = new TimeSpan(20,0,0), End = new TimeSpan(21,0,0) },
            new { Period = "P16", Time = "09:00 PM - 10:00 PM", Start = new TimeSpan(21,0,0), End = new TimeSpan(22,0,0) },
            new { Period = "P17", Time = "10:00 PM - 11:00 PM", Start = new TimeSpan(22,0,0), End = new TimeSpan(23,0,0) },
            new { Period = "P18", Time = "11:00 PM - 12:00 AM", Start = new TimeSpan(23,0,0), End = new TimeSpan(23,59,59) }
        };

        var conflictsByPeriod = await _conflictService.CheckRoomPeriodsAsync(room, date,
            slotsConfig.Select(cfg => (cfg.Start, cfg.End)).ToList(), academicMediumId);

        for (var index = 0; index < slotsConfig.Length; index++)
        {
            var cfg = slotsConfig[index];
            var res = reservations.FirstOrDefault(r => r.StartTime < cfg.End && r.EndTime > cfg.Start);
            if (res != null)
            {
                schedule.Slots.Add(new ScheduleSlotDto
                {
                    Period = cfg.Period,
                    Time = cfg.Time,
                    Status = res.ReservationType.ToString().ToLower(),
                    Details = res.Purpose,
                    OccupiedBy = res.ReservedFor ?? "Academics",
                    Teacher = "Assigned Faculty",
                    ReservationId = res.Id
                });
            }
            else
            {
                var conflict = conflictsByPeriod[index];
                var block = conflict.Conflicts.FirstOrDefault(c => c.Severity == "critical");

                schedule.Slots.Add(new ScheduleSlotDto
                {
                    Period = cfg.Period,
                    Time = cfg.Time,
                    Status = ResolveScheduleStatus(block),
                    Details = block?.Message ?? "Available",
                    OccupiedBy = ResolveAvailabilitySource(block)
                });
            }
        }

        return schedule;
    }

    private static string? ResolveAvailabilitySource(ConflictItem? conflict)
    {
        return conflict?.Type switch
        {
            "classAvailability" => "Institute setup class shift",
            "maintenanceCheck" => "Maintenance",
            "holidayCalendar" => "Academic calendar",
            "roomAvailability" => "Timetable / reservation",
            _ => null
        };
    }

    private static string? ResolveNextAvailableAt(ConflictItem? conflict)
    {
        if (conflict?.Type != "classAvailability")
        {
            return null;
        }

        var marker = " to ";
        var index = conflict.Message.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return null;
        }

        var remainder = conflict.Message[(index + marker.Length)..];
        var endIndex = remainder.IndexOf(" based on", StringComparison.OrdinalIgnoreCase);
        return endIndex > 0 ? remainder[..endIndex] : null;
    }

    private static string ResolveScheduleStatus(ConflictItem? conflict)
    {
        return conflict?.Type switch
        {
            "classAvailability" => "class",
            "maintenanceCheck" => "maintenance",
            "holidayCalendar" => "event",
            "roomAvailability" => "reserved",
            _ => "free"
        };
    }
}
