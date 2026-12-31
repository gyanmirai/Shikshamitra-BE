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
    public async Task<AcademicCalendarSettingDto> GetCalendarSettingsAsync(Guid academicMediumId)
    {
        var setting = await _settingRepository.FirstOrDefaultAsync(s => s.AcademicMediumId == academicMediumId);
        if (setting == null)
        {
            // Seed a default
            var id = GuidGenerator.Create();
            setting = new AcademicCalendarSetting(id, CurrentTenant.Id, academicMediumId);
            await _settingRepository.InsertAsync(setting);
        }
        return ObjectMapper.Map<AcademicCalendarSetting, AcademicCalendarSettingDto>(setting);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_Settings.Edit)]
    public async Task<AcademicCalendarSettingDto> CreateCalendarSettingsAsync(AcademicCalendarSettingDto input)
    {
        if (!input.AcademicMediumId.HasValue)
        {
            throw new UserFriendlyException("Academic medium is required for calendar settings.");
        }

        var id = GuidGenerator.Create();
        var setting = new AcademicCalendarSetting(id, CurrentTenant.Id, input.AcademicMediumId.Value);
        ApplySettings(setting, input);

        await _settingRepository.InsertAsync(setting);

        await _auditWriter.WriteAsync(
            Guid.Empty,
            CalendarAuditAction.SettingsUpdated,
            beforeJson: null,
            afterJson: System.Text.Json.JsonSerializer.Serialize(setting),
            entityType: "Calendar Settings",
            entityName: "Calendar Settings",
            reason: "Calendar settings created");

        return ObjectMapper.Map<AcademicCalendarSetting, AcademicCalendarSettingDto>(setting);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_Settings.Edit)]
    public async Task<AcademicCalendarSettingDto> UpdateCalendarSettingsAsync(Guid id, AcademicCalendarSettingDto input)
    {
        var setting = await _settingRepository.GetAsync(id);
        var oldVal = System.Text.Json.JsonSerializer.Serialize(setting);

        ApplySettings(setting, input);

        await _settingRepository.UpdateAsync(setting);

        await _auditWriter.WriteAsync(
            Guid.Empty,
            CalendarAuditAction.SettingsUpdated,
            beforeJson: oldVal,
            afterJson: System.Text.Json.JsonSerializer.Serialize(setting),
            entityType: "Calendar Settings",
            entityName: "Calendar Settings");

        return ObjectMapper.Map<AcademicCalendarSetting, AcademicCalendarSettingDto>(setting);
    }

    // ─── Dashboard statistics ────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_Dashboard.View)]
    public async Task<CalendarDashboardDto> GetCalendarDashboardAsync(Guid academicMediumId)
    {
        var calendar = await _calendarRepository.FirstOrDefaultAsync(c =>
            c.AcademicMediumId == academicMediumId && c.IsDefault);

        if (calendar == null)
        {
            calendar = await _calendarRepository.FirstOrDefaultAsync(c =>
                c.AcademicMediumId == academicMediumId);
        }

        var db = new CalendarDashboardDto { AcademicMediumId = academicMediumId };

        if (calendar != null)
        {
            var days = await _calendarDayRepository.GetListAsync(d => d.AcademicCalendarId == calendar.Id && d.Status == CalendarDayStatus.Active);

            db.TotalWorkingDays = days.Count(d => d.DayType == DayType.WorkingDay);
            db.TotalHolidays = days.Count(d => d.DayType == DayType.Holiday);
            db.TotalVacationDays = days.Count(d => d.DayType == DayType.Vacation);
            db.TotalHalfDays = days.Count(d => d.DayType == DayType.HalfDay);
            db.TotalEvents = days.Count(d => d.DayType == DayType.Event);
            db.TotalExamDays = days.Count(d => d.DayType == DayType.Exam);
            db.TotalPtmDays = days.Count(d => d.DayType == DayType.PTM);
            db.TotalEmergencyClosures = days.Count(d => d.DayType == DayType.EmergencyClosure);

            var pendingLogs = await _impactLogRepository.CountAsync(i =>
                days.Select(d => d.Id).Contains(i.AcademicCalendarDayId) &&
                i.Status == CalendarImpactStatus.Pending);
            db.PendingImpactLogsCount = (int)pendingLogs;

            var upcoming = days.Where(d => d.Date >= DateTime.Today)
                              .OrderBy(d => d.Date)
                              .Take(5)
                              .ToList();
            db.UpcomingDays = ObjectMapper.Map<List<AcademicCalendarDay>, List<AcademicCalendarDayDto>>(upcoming);
        }

        return db;
    }

    private static void ApplySettings(AcademicCalendarSetting setting, AcademicCalendarSettingDto input)
    {
        setting.WeekendRule = input.WeekendRule;
        setting.AllowClassSpecificHolidays = input.AllowClassSpecificHolidays;
        setting.AllowDivisionSpecificHolidays = input.AllowDivisionSpecificHolidays;
        setting.EnableHolidayCategories = input.EnableHolidayCategories;
        setting.EnableVacationRanges = input.EnableVacationRanges;
        setting.EnableHalfDayRules = input.EnableHalfDayRules;
        setting.BlockTimetableOnHoliday = input.BlockTimetableOnHoliday;
        setting.BlockTimetableOnVacation = input.BlockTimetableOnVacation;
        setting.BlockTimetableOnEmergencyClosure = input.BlockTimetableOnEmergencyClosure;
        setting.BlockHomeworkDueDateOnHoliday = input.BlockHomeworkDueDateOnHoliday;
        setting.BlockHomeworkDueDateOnVacation = input.BlockHomeworkDueDateOnVacation;
        setting.BlockExamScheduleOnHoliday = input.BlockExamScheduleOnHoliday;
        setting.BlockExamScheduleOnVacation = input.BlockExamScheduleOnVacation;
        setting.AllowExamOnHalfDay = input.AllowExamOnHalfDay;
        setting.BlockLessonPlanOnHoliday = input.BlockLessonPlanOnHoliday;
        setting.BlockLessonPlanOnVacation = input.BlockLessonPlanOnVacation;
        setting.BlockOnlineClassOnHoliday = input.BlockOnlineClassOnHoliday;
        setting.BlockOnlineClassOnEventDay = input.BlockOnlineClassOnEventDay;
        setting.AutoExemptAttendanceOnHoliday = input.AutoExemptAttendanceOnHoliday;
        setting.AutoExemptAttendanceOnVacation = input.AutoExemptAttendanceOnVacation;
        setting.EnableEmergencyClosure = input.EnableEmergencyClosure;
        setting.EmergencyClosureRequiresPrincipalApproval = input.EmergencyClosureRequiresPrincipalApproval;
        setting.AutoScanImpactedActivities = input.AutoScanImpactedActivities;
        setting.RescheduleMode = input.RescheduleMode;
        setting.NotifyTeachersOnCalendarChange = input.NotifyTeachersOnCalendarChange;
        setting.NotifyParentsOnCalendarChange = input.NotifyParentsOnCalendarChange;
        setting.NotifyStudentsOnCalendarChange = input.NotifyStudentsOnCalendarChange;
        setting.NotifyStaffOnCalendarChange = input.NotifyStaffOnCalendarChange;
        setting.CalendarVisibility = input.CalendarVisibility;
        setting.RequireReasonForPublishedCalendarChange = input.RequireReasonForPublishedCalendarChange;
    }
}
