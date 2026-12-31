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
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_Settings.View)]
    public async Task<List<AcademicCalendarWorkingHourDto>> GetWorkingHoursAsync(Guid calendarId)
    {
        var items = await _workingHourRepository.GetListAsync(w => w.AcademicCalendarId == calendarId);
        return ObjectMapper.Map<List<AcademicCalendarWorkingHour>, List<AcademicCalendarWorkingHourDto>>(items);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_Settings.Edit)]
    public async Task<AcademicCalendarWorkingHourDto> CreateWorkingHourAsync(Guid calendarId, AcademicCalendarWorkingHourDto input)
    {
        var id = GuidGenerator.Create();
        var wh = new AcademicCalendarWorkingHour(
            id,
            CurrentTenant.Id,
            calendarId,
            input.StartTime,
            input.EndTime,
            input.ShiftType,
            input.StandardId,
            input.DivisionId,
            input.RecessStartTime,
            input.RecessEndTime,
            input.IsDefault
        );
        await _workingHourRepository.InsertAsync(wh);

        await _auditWriter.WriteAsync(
            wh.AcademicCalendarId,
            CalendarAuditAction.WorkingHourAdded,
            beforeJson: null,
            afterJson: System.Text.Json.JsonSerializer.Serialize(wh),
            entityType: "Working Hours",
            entityName: $"{wh.ShiftType} shift ({wh.StartTime:hh\\:mm}-{wh.EndTime:hh\\:mm})");

        return ObjectMapper.Map<AcademicCalendarWorkingHour, AcademicCalendarWorkingHourDto>(wh);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_Settings.Edit)]
    public async Task<AcademicCalendarWorkingHourDto> UpdateWorkingHourAsync(Guid id, AcademicCalendarWorkingHourDto input)
    {
        var wh = await _workingHourRepository.GetAsync(id);
        var oldVal = System.Text.Json.JsonSerializer.Serialize(wh);

        wh.Update(
            input.StartTime,
            input.EndTime,
            input.ShiftType,
            input.StandardId,
            input.DivisionId,
            input.RecessStartTime,
            input.RecessEndTime,
            input.IsDefault
        );
        await _workingHourRepository.UpdateAsync(wh);

        await _auditWriter.WriteAsync(
            wh.AcademicCalendarId,
            CalendarAuditAction.WorkingHourUpdated,
            beforeJson: oldVal,
            afterJson: System.Text.Json.JsonSerializer.Serialize(wh),
            entityType: "Working Hours",
            entityName: $"{wh.ShiftType} shift ({wh.StartTime:hh\\:mm}-{wh.EndTime:hh\\:mm})");

        return ObjectMapper.Map<AcademicCalendarWorkingHour, AcademicCalendarWorkingHourDto>(wh);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_Settings.Edit)]
    public async Task DeleteWorkingHourAsync(Guid id)
    {
        var wh = await _workingHourRepository.GetAsync(id);
        var oldVal = System.Text.Json.JsonSerializer.Serialize(wh);

        await _workingHourRepository.DeleteAsync(id);

        await _auditWriter.WriteAsync(
            wh.AcademicCalendarId,
            CalendarAuditAction.WorkingHourDeleted,
            beforeJson: oldVal,
            afterJson: null,
            entityType: "Working Hours",
            entityName: $"{wh.ShiftType} shift ({wh.StartTime:hh\\:mm}-{wh.EndTime:hh\\:mm})");
    }

    // ─── Date Validation ────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.View)]
    public async Task<CheckDateResponseDto> CheckDateAsync(CheckDateQueryDto input)
    {
        var inputDate = input.Date.DateTime;
        // Find the default active calendar for the requested medium and date range first.
        var calendar = await _calendarRepository.FirstOrDefaultAsync(c =>
            (!input.AcademicMediumId.HasValue || c.AcademicMediumId == input.AcademicMediumId.Value) &&
            c.Status == CalendarStatus.Published &&
            inputDate.Date >= c.StartDate.Date &&
            inputDate.Date <= c.EndDate.Date);

        if (calendar == null)
        {
            return new CheckDateResponseDto
            {
                IsAllowed = true,
                Date = inputDate,
                Message = "No active published academic calendar covers this date. Date is allowed by default."
            };
        }

        // Search for day config
        var day = await _calendarDayRepository.FirstOrDefaultAsync(d =>
            d.AcademicCalendarId == calendar.Id &&
            d.Date.Date == inputDate.Date &&
            d.Status == CalendarDayStatus.Active &&
            (d.AppliesToAll ||
             (input.StandardId.HasValue && d.StandardId == input.StandardId.Value &&
              (!d.DivisionId.HasValue || (input.DivisionId.HasValue && d.DivisionId == input.DivisionId.Value)))));

        if (day == null)
        {
            return new CheckDateResponseDto
            {
                IsAllowed = true,
                Date = inputDate,
                Message = "Active working day."
            };
        }

        // Apply rules based on validation request type
        bool isBlocked = CalendarDayBlockingRules.Blocks(day.DayType, input.ValidationType);
        string blockingReason = string.Equals(input.ValidationType.ToLowerInvariant(), "attendance", StringComparison.Ordinal)
            ? "AttendanceExemption"
            : day.DayType.ToString();

        if (isBlocked)
        {
            // Suggest next working day (recursive scan)
            var nextWorking = inputDate.AddDays(1);
            while (nextWorking <= calendar.EndDate)
            {
                var nextDay = await _calendarDayRepository.FirstOrDefaultAsync(d =>
                    d.AcademicCalendarId == calendar.Id &&
                    d.Date.Date == nextWorking.Date &&
                    d.Status == CalendarDayStatus.Active &&
                    (d.AppliesToAll || (input.StandardId.HasValue && d.StandardId == input.StandardId.Value)));

                bool nextBlocked = nextDay != null
                    && CalendarDayBlockingRules.Blocks(nextDay.DayType, input.ValidationType);

                if (!nextBlocked)
                {
                    break;
                }
                nextWorking = nextWorking.AddDays(1);
            }

            return new CheckDateResponseDto
            {
                IsAllowed = false,
                Date = inputDate,
                DayType = day.DayType,
                Title = day.Title,
                Message = $"Date blocked: {inputDate:MMM dd} falls on {day.Title} ({day.DayType}).",
                BlockingReason = blockingReason,
                SuggestedNextWorkingDate = nextWorking
            };
        }

        return new CheckDateResponseDto
        {
            IsAllowed = true,
            Date = inputDate,
            DayType = day.DayType,
            Title = day.Title,
            Message = "Date is allowed."
        };
    }

    // ─── Emergency Closures ─────────────────────────────────────────────────
}
