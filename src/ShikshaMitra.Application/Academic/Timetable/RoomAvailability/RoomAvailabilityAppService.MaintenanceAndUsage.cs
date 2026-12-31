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

public partial class RoomAvailabilityAppService
{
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
