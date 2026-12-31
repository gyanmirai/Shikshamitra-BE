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
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_EmergencyClosure.View)]
    public async Task<PagedResultDto<EmergencyClosureListItemDto>> GetEmergencyClosuresAsync(
        Guid? academicMediumId,
        CalendarDayStatus? status,
        int skipCount = 0,
        int maxResultCount = 10)
    {
        var dayQuery = await _calendarDayRepository.GetQueryableAsync();
        var calendarQuery = await _calendarRepository.GetQueryableAsync();
        var query =
            from day in dayQuery
            join calendar in calendarQuery on day.AcademicCalendarId equals calendar.Id
            where day.DayType == DayType.EmergencyClosure
            select new { day, calendar };

        if (academicMediumId.HasValue)
        {
            query = query.Where(x => x.calendar.AcademicMediumId == academicMediumId.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(x => x.day.Status == status.Value);
        }

        var totalCount = query.Count();
        var rows = query
            .OrderByDescending(x => x.day.Date)
            .ThenByDescending(x => x.day.CreationTime)
            .Skip(skipCount)
            .Take(maxResultCount)
            .ToList();

        var dayIds = rows.Select(x => x.day.Id).ToList();
        var impacts = await _impactLogRepository.GetListAsync(i => dayIds.Contains(i.AcademicCalendarDayId));
        var items = rows.Select(x =>
        {
            var dayImpacts = impacts.Where(i => i.AcademicCalendarDayId == x.day.Id).ToList();
            var audience = AcademicEmergencyClosureNotificationSource.ReadAudience(x.calendar, x.day.Id);
            return new EmergencyClosureListItemDto
            {
                Id = x.day.Id,
                AcademicCalendarId = x.day.AcademicCalendarId,
                CalendarName = x.calendar.Name,
                Date = x.day.Date,
                StartTime = x.day.StartTime,
                EndTime = x.day.EndTime,
                Title = x.day.Title,
                Description = x.day.Description,
                AppliesToAll = x.day.AppliesToAll,
                StandardId = x.day.StandardId,
                DivisionId = x.day.DivisionId,
                Status = x.day.Status,
                ChangeReason = x.day.ChangeReason,
                AutoScanImpacts = x.day.AutoScanImpacts,
                NotifyTeachers = audience?.Teachers == true,
                NotifyParents = audience?.Guardians == true,
                NotifyStudents = audience?.Students == true,
                ImpactCount = dayImpacts.Count,
                PendingImpactCount = dayImpacts.Count(i =>
                    i.Status == CalendarImpactStatus.Pending ||
                    i.Status == CalendarImpactStatus.Suggested)
            };
        }).ToList();

        return new PagedResultDto<EmergencyClosureListItemDto>(totalCount, items);
    }

    [UnitOfWork(isTransactional: true)]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_EmergencyClosure.Add)]
    public async Task<List<AcademicCalendarDayDto>> CreateEmergencyClosureAsync(CreateEmergencyClosureDto input)
    {
        var startDate = (input.StartDate ?? input.Date).DateTime.Date;
        var endDate = (input.EndDate ?? input.StartDate ?? input.Date).DateTime.Date;

        if (endDate < startDate)
        {
            throw new UserFriendlyException("Closure end date cannot be before the start date.");
        }

        if (input.StartTime.HasValue != input.EndTime.HasValue)
        {
            throw new UserFriendlyException("Both start time and end time are required for a partial-day closure.");
        }

        if (input.StartTime.HasValue && input.EndTime.HasValue && input.EndTime <= input.StartTime)
        {
            throw new UserFriendlyException("Closure end time must be after the start time.");
        }

        var policy = await RequireEmergencyClosureActivationAsync(input.AcademicMediumId);
        input.AutoScanImpacts &= policy?.AutoScanImpactedActivities ?? true;

        var results = new List<AcademicCalendarDayDto>();
        for (var closureDate = startDate; closureDate <= endDate; closureDate = closureDate.AddDays(1))
        {
            var calendar = await ResolveCalendarForEmergencyClosureAsync(input.AcademicMediumId, closureDate);
            await CreateEmergencyClosureForDateAsync(input, closureDate, calendar, results);
        }

        return results;
    }

    [UnitOfWork(isTransactional: true)]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_EmergencyClosure.Edit)]
    public async Task<AcademicCalendarDayDto> UpdateEmergencyClosureAsync(Guid dayId, UpdateEmergencyClosureDto input)
    {
        var day = await _calendarDayRepository.GetAsync(dayId);
        var targetDate = (input.StartDate ?? input.EndDate)?.DateTime.Date ?? day.Date.Date;
        if (day.DayType != DayType.EmergencyClosure)
        {
            throw new UserFriendlyException("Selected day is not an emergency closure.");
        }

        if (day.Status != CalendarDayStatus.Active)
        {
            throw new UserFriendlyException("Cannot update a cancelled emergency closure.");
        }

        if (input.StartTime.HasValue != input.EndTime.HasValue)
        {
            throw new UserFriendlyException("Both start time and end time are required for a partial-day closure.");
        }

        if (input.StartTime.HasValue && input.EndTime.HasValue && input.EndTime <= input.StartTime)
        {
            throw new UserFriendlyException("Closure end time must be after the start time.");
        }

        if (input.EndDate.HasValue && input.EndDate.Value.DateTime.Date < targetDate)
        {
            throw new UserFriendlyException("Closure end date cannot be before the start date.");
        }

        var calendar = await _calendarRepository.GetAsync(day.AcademicCalendarId);
        var policy = await RequireEmergencyClosureActivationAsync(calendar.AcademicMediumId);
        input.AutoScanImpacts &= policy?.AutoScanImpactedActivities ?? true;
        await _calendarManager.ValidateDayRangeAsync(calendar, targetDate);

        var targetStandardIds = input.AppliesToAll
            ? new List<Guid>()
            : input.StandardIds is { Count: > 0 }
                ? input.StandardIds.Distinct().ToList()
                : new List<Guid>();

        if (!input.AppliesToAll && targetStandardIds.Count == 0)
        {
            throw new UserFriendlyException("Select at least one class when the closure does not apply to all.");
        }

        if (input.AppliesToAll)
        {
            var duplicate = await _calendarDayRepository.FirstOrDefaultAsync(d =>
                d.AcademicCalendarId == day.AcademicCalendarId &&
                d.Date.Date == targetDate &&
                d.Status == CalendarDayStatus.Active &&
                d.Id != day.Id);

            if (duplicate != null)
            {
                throw new UserFriendlyException($"A calendar day configuration already exists for {targetDate:yyyy-MM-dd}. Delete or update it instead.");
            }
        }
        else
        {
            foreach (var standardId in targetStandardIds)
            {
                var duplicate = await _calendarDayRepository.FirstOrDefaultAsync(d =>
                    d.AcademicCalendarId == day.AcademicCalendarId &&
                    d.Date.Date == targetDate &&
                    d.Status == CalendarDayStatus.Active &&
                    d.Id != day.Id &&
                    (d.AppliesToAll || d.StandardId == standardId));

                if (duplicate != null)
                {
                    throw new UserFriendlyException($"A calendar day configuration already exists for {targetDate:yyyy-MM-dd}. Delete or update it instead.");
                }
            }
        }

        var previousPlacement = AcademicEmergencyClosurePlacement.From(day);
        var beforeJson = System.Text.Json.JsonSerializer.Serialize(day);

        day.Update(
            targetDate,
            DayType.EmergencyClosure,
            input.Title,
            input.Description,
            input.AppliesToAll,
            input.AppliesToAll ? null : targetStandardIds.FirstOrDefault(),
            null,
            HolidayCategory.WeatherEmergency,
            input.StartTime,
            input.EndTime,
            changeReason: "Emergency closure updated by administrator",
            autoScanImpacts: input.AutoScanImpacts
        );

        await _calendarDayRepository.UpdateAsync(day);

        await _auditWriter.WriteAsync(
            day.AcademicCalendarId,
            CalendarAuditAction.DayUpdated,
            beforeJson: beforeJson,
            afterJson: System.Text.Json.JsonSerializer.Serialize(day),
            entityType: "Emergency Closure",
            entityName: day.Title,
            reason: "Emergency closure updated by administrator",
            academicCalendarDayId: day.Id,
            module: "EmergencyClosure");

        await LazyServiceProvider.LazyGetRequiredService<AcademicEmergencyClosureNotification>().ChangeAsync(calendar, day, previousPlacement,
            new AcademicEmergencyClosureAudience(input.NotifyTeachers, input.NotifyParents, input.NotifyStudents));

        return ObjectMapper.Map<AcademicCalendarDay, AcademicCalendarDayDto>(day);
    }

    private async Task<AcademicCalendarSetting?> RequireEmergencyClosureActivationAsync(Guid? academicMediumId)
    {
        var setting = academicMediumId.HasValue
            ? await _settingRepository.FirstOrDefaultAsync(row => row.TenantId == CurrentTenant.Id && row.AcademicMediumId == academicMediumId.Value)
            : null;
        if (setting?.EnableEmergencyClosure == false)
            throw new UserFriendlyException("Emergency closures are disabled for this academic medium.");
        if (setting?.EmergencyClosureRequiresPrincipalApproval == true)
            await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_EmergencyClosure.Approve);
        return setting;
    }

    private async Task CreateEmergencyClosureForDateAsync(
        CreateEmergencyClosureDto input,
        DateTime inputDate,
        AcademicCalendar calendar,
        List<AcademicCalendarDayDto> results)
    {
        var notifications = LazyServiceProvider.LazyGetRequiredService<AcademicEmergencyClosureNotification>();
        var selection = new AcademicEmergencyClosureAudience(input.NotifyTeachers, input.NotifyParents, input.NotifyStudents);
        // Create Day records for each standard/division if specific standards are requested
        if (!input.AppliesToAll && input.StandardIds != null && input.StandardIds.Count > 0)
        {
            foreach (var stdId in input.StandardIds)
            {
                var dayId = GuidGenerator.Create();
                var day = new AcademicCalendarDay(
                    dayId,
                    CurrentTenant.Id,
                    calendar.Id,
                    inputDate,
                    DayType.EmergencyClosure,
                    input.Title,
                    input.Description,
                    appliesToAll: false,
                    standardId: stdId,
                    divisionId: null,
                    holidayCategory: HolidayCategory.WeatherEmergency,
                    startTime: input.StartTime,
                    endTime: input.EndTime,
                    autoScanImpacts: input.AutoScanImpacts
                );
                await _calendarDayRepository.InsertAsync(day);
                results.Add(ObjectMapper.Map<AcademicCalendarDay, AcademicCalendarDayDto>(day));

                if (input.AutoScanImpacts)
                {
                    var impacts = await _calendarManager.ScanImpactsAsync(day);
                    foreach (var imp in impacts)
                    {
                        await _impactLogRepository.InsertAsync(imp);
                    }
                }

                await _auditWriter.WriteAsync(
                    calendar.Id,
                    CalendarAuditAction.EmergencyClosureDeclared,
                    beforeJson: null,
                    afterJson: System.Text.Json.JsonSerializer.Serialize(day),
                    entityType: "Emergency Closure",
                    entityName: day.Title,
                    reason: "Emergency Closure Declared for class: " + input.Title,
                    academicCalendarDayId: day.Id,
                    module: "EmergencyClosure");

                await notifications.DeclareAsync(calendar, day, selection);
            }
        }
        else
        {
            // Global emergency closure
            var dayId = GuidGenerator.Create();
            var day = new AcademicCalendarDay(
                dayId,
                CurrentTenant.Id,
                calendar.Id,
                inputDate,
                DayType.EmergencyClosure,
                input.Title,
                input.Description,
                appliesToAll: true,
                standardId: null,
                divisionId: null,
                holidayCategory: HolidayCategory.WeatherEmergency,
                startTime: input.StartTime,
                endTime: input.EndTime,
                autoScanImpacts: input.AutoScanImpacts
            );
            await _calendarDayRepository.InsertAsync(day);
            results.Add(ObjectMapper.Map<AcademicCalendarDay, AcademicCalendarDayDto>(day));

            if (input.AutoScanImpacts)
            {
                var impacts = await _calendarManager.ScanImpactsAsync(day);
                foreach (var imp in impacts)
                {
                    await _impactLogRepository.InsertAsync(imp);
                }
            }

            // Keep a distinct module for filtering while still surfacing it in calendar audit logs.
            await _auditWriter.WriteAsync(
                calendar.Id,
                CalendarAuditAction.EmergencyClosureDeclared,
                beforeJson: null,
                afterJson: System.Text.Json.JsonSerializer.Serialize(day),
                entityType: "Emergency Closure",
                entityName: day.Title,
                reason: "Emergency Closure Declared globally: " + input.Title,
                academicCalendarDayId: day.Id,
                module: "EmergencyClosure");

            await notifications.DeclareAsync(calendar, day, selection);
        }
    }

    private async Task<AcademicCalendar> ResolveCalendarForEmergencyClosureAsync(Guid academicMediumId, DateTime inputDate)
    {
        var requestedDate = inputDate.Date;
        var matchingCalendars = await _calendarRepository.GetListAsync(c =>
            c.AcademicMediumId == academicMediumId &&
            c.Status != CalendarStatus.Archived &&
            requestedDate >= c.StartDate.Date &&
            requestedDate <= c.EndDate.Date);
        var calendar = matchingCalendars
            .OrderBy(c => c.Status == CalendarStatus.Published ? 0 : c.IsDefault ? 1 : 2)
            .ThenByDescending(c => c.CreationTime)
            .FirstOrDefault();

        if (calendar != null)
        {
            return calendar;
        }

        var academicYear = await _academicYearRepository.FirstOrDefaultAsync(y =>
            requestedDate >= y.StartDate.Date &&
            requestedDate <= y.EndDate.Date);

        if (academicYear == null)
        {
            throw new UserFriendlyException("Cannot declare emergency closure: No academic year covers this date for the selected medium.");
        }

        var existingMediumCalendars = await _calendarRepository.GetListAsync(c =>
            c.AcademicMediumId == academicMediumId &&
            c.Status != CalendarStatus.Archived);
        var medium = await _academicMediumRepository.GetAsync(academicMediumId);
        var calendarName = BuildAutoCalendarName(medium.Name, existingMediumCalendars);
        var autoCalendar = await _calendarManager.CreateAsync(
            academicMediumId,
            academicYear.Id,
            calendarName,
            academicYear.StartDate,
            academicYear.EndDate,
            "System-created calendar for emergency closure entries.",
            isDefault: existingMediumCalendars.All(c => !c.IsDefault));

        var settings = await _settingRepository.FirstOrDefaultAsync(s => s.AcademicMediumId == academicMediumId);
        if (settings != null)
        {
            await _calendarManager.GenerateWeekendDaysAsync(autoCalendar, settings.WeekendRule);
        }

        await _calendarRepository.InsertAsync(autoCalendar);

        await _auditWriter.WriteAsync(
            autoCalendar.Id,
            CalendarAuditAction.CalendarCreated,
            beforeJson: null,
            afterJson: System.Text.Json.JsonSerializer.Serialize(autoCalendar),
            entityType: "Academic Calendar",
            entityName: autoCalendar.Name,
            reason: "Calendar auto-created while declaring emergency closure.",
            module: "EmergencyClosure");

        return autoCalendar;
    }

    private static string BuildAutoCalendarName(string mediumName, IReadOnlyCollection<AcademicCalendar> existingCalendars)
    {
        var baseName = $"{mediumName} Academic Calendar";
        if (existingCalendars.All(c => !string.Equals(c.Name, baseName, StringComparison.OrdinalIgnoreCase)))
        {
            return baseName;
        }

        var index = 2;
        string candidate;
        do
        {
            candidate = $"{baseName} {index}";
            index++;
        }
        while (existingCalendars.Any(c => string.Equals(c.Name, candidate, StringComparison.OrdinalIgnoreCase)));

        return candidate;
    }

    [UnitOfWork(isTransactional: true)]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_EmergencyClosure.Delete)]
    public async Task CancelEmergencyClosureAsync(Guid dayId)
    {
        var day = await _calendarDayRepository.GetAsync(dayId);
        if (day.DayType != DayType.EmergencyClosure)
        {
            throw new UserFriendlyException("Selected day is not an emergency closure.");
        }

        var wasActive = day.Status == CalendarDayStatus.Active;
        var beforeJson = System.Text.Json.JsonSerializer.Serialize(day);
        day.Cancel("Emergency closure cancelled by administrator");
        await _calendarDayRepository.UpdateAsync(day);
        await _auditWriter.WriteAsync(
            day.AcademicCalendarId,
            CalendarAuditAction.DayUpdated,
            beforeJson: beforeJson,
            afterJson: System.Text.Json.JsonSerializer.Serialize(day),
            entityType: "Emergency Closure",
            entityName: day.Title,
            reason: "Emergency closure cancelled by administrator",
            academicCalendarDayId: day.Id,
            module: "EmergencyClosure");

        // Cancel associated impact logs
        var impacts = await _impactLogRepository.GetListAsync(i => i.AcademicCalendarDayId == dayId);
        foreach (var imp in impacts)
        {
            imp.Resolve(CurrentUser.Id ?? Guid.Empty, "Closure cancelled");
            await _impactLogRepository.UpdateAsync(imp);
        }

        if (wasActive)
            await LazyServiceProvider.LazyGetRequiredService<AcademicEmergencyClosureNotification>().ReopenAsync(day);
    }

    // ─── Impact Logs ────────────────────────────────────────────────────────
}
