using ShikshaMitra.Constants.Permissions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using EducationMedium = ShikshaMitra.TenantSettings.EducationMediums.EducationMedium;
using ShikshaMitra.Academic.Timetable.RoomAvailability;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Calendar;

public partial class AcademicCalendarAppService
{
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_ImpactLogs.View)]
    public async Task<PagedResultDto<CalendarImpactLogDto>> GetImpactLogsAsync(
        Guid? calendarDayId,
        CalendarImpactType? impactType,
        CalendarImpactStatus? status,
        int skipCount = 0,
        int maxResultCount = 10)
    {
        var query = await _impactLogRepository.GetQueryableAsync();

        if (calendarDayId.HasValue)
        {
            query = query.Where(x => x.AcademicCalendarDayId == calendarDayId.Value);
        }

        if (impactType.HasValue)
        {
            query = query.Where(x => x.ImpactType == impactType.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(x => x.Status == status.Value);
        }

        var totalCount = query.Count();
        var items = query.OrderByDescending(x => x.CreationTime)
                         .Skip(skipCount)
                         .Take(maxResultCount)
                         .ToList();

        return new PagedResultDto<CalendarImpactLogDto>(
            totalCount,
            ObjectMapper.Map<List<CalendarImpactLog>, List<CalendarImpactLogDto>>(items)
        );
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_ImpactLogs.View)]
    public async Task<List<CalendarImpactLogDto>> GetImpactLogsByDayAsync(Guid calendarDayId)
    {
        var items = await _impactLogRepository.GetListAsync(x => x.AcademicCalendarDayId == calendarDayId);
        return ObjectMapper.Map<List<CalendarImpactLog>, List<CalendarImpactLogDto>>(items);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_ImpactLogs.Edit)]
    public async Task ResolveImpactLogAsync(Guid id, ResolveImpactLogDto input)
    {
        var log = await _impactLogRepository.GetAsync(id);
        log.Resolve(CurrentUser.Id ?? Guid.Empty, input.ResolutionNote);
        await _impactLogRepository.UpdateAsync(log);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_ImpactLogs.Edit)]
    public async Task IgnoreImpactLogAsync(Guid id, IgnoreImpactLogDto input)
    {
        var log = await _impactLogRepository.GetAsync(id);
        log.Ignore(input.Reason);
        await _impactLogRepository.UpdateAsync(log);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_ImpactLogs.Edit)]
    public async Task RescheduleImpactLogAsync(Guid id, RescheduleImpactLogDto input)
    {
        var log = await _impactLogRepository.GetAsync(id);
        log.Reschedule(input.NewDate.DateTime, input.Note);
        await _impactLogRepository.UpdateAsync(log);
    }

    // ─── Audit Logs ─────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_AuditLogs.View)]
    public async Task<PagedResultDto<AcademicCalendarAuditLogDto>> GetAuditLogsAsync(
        Guid? calendarId,
        CalendarAuditAction? action,
        int skipCount = 0,
        int maxResultCount = 10)
    {
        var query = await _auditLogRepository.GetQueryableAsync();
        query = query.Where(x => x.Module == "CalendarManagement" || x.Module == "EmergencyClosure");

        if (calendarId.HasValue)
        {
            query = query.Where(x => x.AcademicCalendarId == calendarId.Value);
        }

        if (action.HasValue)
        {
            query = query.Where(x => x.Action == action.Value);
        }

        var totalCount = await AsyncExecuter.CountAsync(query);
        var items = await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.ChangedAt)
                         .Skip(skipCount)
                         .Take(maxResultCount));

        return new PagedResultDto<AcademicCalendarAuditLogDto>(
            totalCount,
            await MapAuditLogsWithReviewNotesAsync(items)
        );
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_AuditLogs.View)]
    public async Task<List<AcademicCalendarAuditLogDto>> GetAuditLogsByCalendarAsync(Guid calendarId)
    {
        var items = await _auditLogRepository.GetListAsync(x =>
            x.AcademicCalendarId == calendarId &&
            (x.Module == "CalendarManagement" || x.Module == "EmergencyClosure"));
        return await MapAuditLogsWithReviewNotesAsync(items.OrderByDescending(x => x.ChangedAt));
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_AuditLogs.View)]
    public async Task<List<AcademicCalendarAuditLogDto>> GetAuditLogsByDayAsync(Guid calendarDayId)
    {
        var items = await _auditLogRepository.GetListAsync(x =>
            x.AcademicCalendarDayId == calendarDayId &&
            (x.Module == "CalendarManagement" || x.Module == "EmergencyClosure"));
        return await MapAuditLogsWithReviewNotesAsync(items.OrderByDescending(x => x.ChangedAt));
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_AuditLogs.Add)]
    public async Task<AuditLogReviewNoteDto> AddAuditLogReviewNoteAsync(Guid auditLogId, AddAuditLogReviewNoteDto input)
    {
        var auditLog = await _auditLogRepository.GetAsync(auditLogId);
        var noteText = input.Note.Trim();
        if (noteText.Length == 0)
        {
            throw new UserFriendlyException("Review note cannot be empty.");
        }

        var userId = CurrentUser.Id ?? throw new Volo.Abp.Authorization.AbpAuthorizationException(
            "A signed-in user is required to add a review note.");
        var note = new AcademicCalendarAuditReviewNote(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            auditLog.Id,
            userId,
            noteText,
            CurrentUser.Name ?? CurrentUser.UserName,
            CurrentUser.Roles.FirstOrDefault());

        await _auditReviewNoteRepository.InsertAsync(note, autoSave: true);
        return MapReviewNote(note);
    }

    private async Task<List<AcademicCalendarAuditLogDto>> MapAuditLogsWithReviewNotesAsync(IEnumerable<AcademicCalendarAuditLog> items)
    {
        var dtos = items.Select(AcademicCalendarAuditLogProjector.ToDto).ToList();
        if (dtos.Count == 0)
        {
            return dtos;
        }

        var roomFields = dtos.SelectMany(x => x.Diff)
            .Where(x => AcademicCalendarAuditReferenceResolver.IsRoomIdField(x.FieldName))
            .ToList();
        var roomNames = await _auditReferenceResolver.GetRoomDisplayNamesAsync(
            roomFields.SelectMany(x => new[] { x.OldValue, x.NewValue }));
        foreach (var field in roomFields)
        {
            field.DisplayName = AcademicCalendarAuditReferenceResolver.ToRoomFieldDisplayName(field.DisplayName);
            field.OldValue = AcademicCalendarAuditReferenceResolver.ResolveRoomValue(field.OldValue, roomNames);
            field.NewValue = AcademicCalendarAuditReferenceResolver.ResolveRoomValue(field.NewValue, roomNames);
        }

        // Audit snapshots store IDs, but this is a human-facing API. Resolve every user
        // reference so fields such as PublishedByUserId never display opaque GUIDs.
        var userIds = dtos
            .Select(x => x.ChangedByUserId)
            .Concat(dtos.SelectMany(x => x.Diff)
                .Where(x => x.FieldName.EndsWith("UserId", StringComparison.OrdinalIgnoreCase))
                .SelectMany(x => new[] { x.OldValue, x.NewValue })
                .Where(x => Guid.TryParse(x, out _))
                .Select(value => Guid.Parse(value!)))
            .Distinct()
            .ToList();

        var users = userIds.Count == 0
            ? []
            : await _identityUserRepository.GetListAsync(x => userIds.Contains(x.Id));
        var userNames = users.ToDictionary(x => x.Id, GetUserDisplayName);

        foreach (var dto in dtos)
        {
            if (string.IsNullOrWhiteSpace(dto.ChangedByName) && userNames.TryGetValue(dto.ChangedByUserId, out var changedByName))
            {
                dto.ChangedByName = changedByName;
            }

            foreach (var field in dto.Diff.Where(x => x.FieldName.EndsWith("UserId", StringComparison.OrdinalIgnoreCase)))
            {
                field.DisplayName = field.DisplayName.Replace(" User Id", " User", StringComparison.OrdinalIgnoreCase);
                field.OldValue = ResolveUserName(field.OldValue, userNames);
                field.NewValue = ResolveUserName(field.NewValue, userNames);
            }

            foreach (var field in dto.Diff)
            {
                field.OldValue = ToDisplayValue(field.FieldName, field.OldValue, dto.EntityType);
                field.NewValue = ToDisplayValue(field.FieldName, field.NewValue, dto.EntityType);
            }
        }

        var auditLogIds = dtos.Select(x => x.Id).ToList();
        var notes = await _auditReviewNoteRepository.GetListAsync(x => auditLogIds.Contains(x.AuditLogId));
        var notesByAuditLog = notes
            .OrderBy(x => x.CreatedAt)
            .GroupBy(x => x.AuditLogId)
            .ToDictionary(x => x.Key, x => x.Select(MapReviewNote).ToList());

        foreach (var dto in dtos)
        {
            dto.ReviewNotes = notesByAuditLog.GetValueOrDefault(dto.Id) ?? new List<AuditLogReviewNoteDto>();
        }

        return dtos;
    }

    private static string? ResolveUserName(string? value, IReadOnlyDictionary<Guid, string> userNames) =>
        Guid.TryParse(value, out var userId) && userNames.TryGetValue(userId, out var userName)
            ? userName
            : value;

    private static string GetUserDisplayName(Volo.Abp.Identity.IdentityUser user)
    {
        var name = string.Join(" ", new[] { user.Name, user.Surname }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return string.IsNullOrWhiteSpace(name) ? user.UserName : name;
    }

    private static string? ToDisplayValue(string fieldName, string? value, string? entityType)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        if (fieldName.EndsWith("Date", StringComparison.OrdinalIgnoreCase)
            && DateOnly.TryParse(value, out var date))
        {
            return date.ToString("dd-MM-yyyy");
        }

        if (!int.TryParse(value, out var enumValue))
        {
            return value;
        }

        return fieldName.ToLowerInvariant() switch
        {
            "holidaycategory" when Enum.IsDefined(typeof(HolidayCategory), enumValue) => ((HolidayCategory)enumValue).ToString(),
            "daytype" when Enum.IsDefined(typeof(DayType), enumValue) => ((DayType)enumValue).ToString(),
            "status" when string.Equals(entityType, "Academic Calendar", StringComparison.OrdinalIgnoreCase)
                && Enum.IsDefined(typeof(CalendarStatus), enumValue) => ((CalendarStatus)enumValue).ToString(),
            "status" when Enum.IsDefined(typeof(CalendarDayStatus), enumValue) => ((CalendarDayStatus)enumValue).ToString(),
            "shifttype" when Enum.IsDefined(typeof(SchoolShiftType), enumValue) => ((SchoolShiftType)enumValue).ToString(),
            "reschedulemode" when Enum.IsDefined(typeof(RescheduleMode), enumValue) => ((RescheduleMode)enumValue).ToString(),
            "calendarvisibility" when Enum.IsDefined(typeof(CalendarVisibility), enumValue) => ((CalendarVisibility)enumValue).ToString(),
            "impacttype" when Enum.IsDefined(typeof(CalendarImpactType), enumValue) => ((CalendarImpactType)enumValue).ToString(),
            "impactstatus" when Enum.IsDefined(typeof(CalendarImpactStatus), enumValue) => ((CalendarImpactStatus)enumValue).ToString(),
            _ => value
        };
    }

    private static AuditLogReviewNoteDto MapReviewNote(AcademicCalendarAuditReviewNote note) => new()
    {
        Id = note.Id,
        Note = note.Note,
        CreatedBy = note.CreatedByName ?? "Unknown",
        CreatedByRole = note.CreatedByRole,
        CreatedAt = note.CreatedAt
    };

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_AuditLogs.View)]
    public async Task<AcademicCalendarAuditSummaryDto> GetAuditLogsSummaryAsync()
    {
        var query = await _auditLogRepository.GetQueryableAsync();
        query = query.Where(x => x.Module == "CalendarManagement" || x.Module == "EmergencyClosure");

        var now = DateTime.UtcNow;
        var startOfThisWeek = now.AddDays(-7);
        var startOfLastWeek = now.AddDays(-14);

        var totals = await AsyncExecuter.FirstOrDefaultAsync(query
            .GroupBy(row => 1)
            .Select(group => new
            {
                Total = group.Count(),
                ThisWeek = group.Count(row => row.ChangedAt >= startOfThisWeek),
                LastWeek = group.Count(row => row.ChangedAt >= startOfLastWeek && row.ChangedAt < startOfThisWeek),
                LastSyncedAt = group.Max(row => row.ChangedAt)
            }));

        var mostActive = await AsyncExecuter.FirstOrDefaultAsync(query
            .Where(x => x.ChangedAt >= startOfThisWeek)
            .GroupBy(x => x.ChangedByUserId)
            .Select(g => new AcademicCalendarAuditActiveUserDto
            {
                UserId = g.Key,
                Name = g.Where(x => x.ActorNameSnapshot != null).Select(x => x.ActorNameSnapshot).FirstOrDefault() ?? "Unknown User",
                Role = g.Where(x => x.ActorRoleSnapshot != null).Select(x => x.ActorRoleSnapshot).FirstOrDefault(),
                ActionCount = g.Count()
            })
            .OrderByDescending(x => x.ActionCount));

        return new AcademicCalendarAuditSummaryDto
        {
            TotalAuditEvents = totals?.Total ?? 0,
            ChangesThisWeek = totals?.ThisWeek ?? 0,
            ChangesLastWeek = totals?.LastWeek ?? 0,
            // Risk classification is out of scope for this pass — no risk engine exists yet, so this
            // stays 0 rather than fabricating a number. See implementation plan for the deferred item.
            CriticalChanges = 0,
            MostActiveUser = mostActive,
            LastSyncedAt = totals?.LastSyncedAt ?? now
        };
    }

    // ─── Settings ───────────────────────────────────────────────────────────
}
