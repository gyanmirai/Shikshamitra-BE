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

[Authorize]
[RemoteService(false)]
public partial class AcademicCalendarAppService : ApplicationService, IAcademicCalendarAppService
{
    private readonly IRepository<AcademicCalendar, Guid> _calendarRepository;
    private readonly IRepository<AcademicCalendarDay, Guid> _calendarDayRepository;
    private readonly IRepository<AcademicCalendarWorkingHour, Guid> _workingHourRepository;
    private readonly IRepository<AcademicCalendarSetting, Guid> _settingRepository;
    private readonly IRepository<CalendarImpactLog, Guid> _impactLogRepository;
    private readonly IRepository<AcademicCalendarAuditLog, Guid> _auditLogRepository;
    private readonly IRepository<AcademicCalendarAuditReviewNote, Guid> _auditReviewNoteRepository;
    private readonly IAcademicYearRepository _academicYearRepository;
    private readonly IRepository<EducationMedium, Guid> _academicMediumRepository;
    private readonly IAcademicCalendarManager _calendarManager;
    private readonly AcademicCalendarAuditWriter _auditWriter;
    private readonly RoomConflictService _roomConflictService;
    private readonly IRepository<ExamType, Guid> _examTypeRepository;
    private readonly IRepository<Exam, Guid> _examRepository;
    private readonly IRepository<Standard, Guid> _standardRepository;
    private readonly IRepository<EducationMediumStage, Guid> _educationMediumStageRepository;
    private readonly IRepository<IdentityUser, Guid> _identityUserRepository;
    private readonly AcademicCalendarAuditReferenceResolver _auditReferenceResolver;

    public AcademicCalendarAppService(
        IRepository<AcademicCalendar, Guid> calendarRepository,
        IRepository<AcademicCalendarDay, Guid> calendarDayRepository,
        IRepository<AcademicCalendarWorkingHour, Guid> workingHourRepository,
        IRepository<AcademicCalendarSetting, Guid> settingRepository,
        IRepository<CalendarImpactLog, Guid> impactLogRepository,
        IRepository<AcademicCalendarAuditLog, Guid> auditLogRepository,
        IRepository<AcademicCalendarAuditReviewNote, Guid> auditReviewNoteRepository,
        IAcademicYearRepository academicYearRepository,
        IRepository<EducationMedium, Guid> academicMediumRepository,
        IAcademicCalendarManager calendarManager,
        AcademicCalendarAuditWriter auditWriter,
        RoomConflictService roomConflictService,
        IRepository<ExamType, Guid> examTypeRepository,
        IRepository<Exam, Guid> examRepository,
        IRepository<Standard, Guid> standardRepository,
        IRepository<EducationMediumStage, Guid> educationMediumStageRepository,
        IRepository<IdentityUser, Guid> identityUserRepository,
        AcademicCalendarAuditReferenceResolver auditReferenceResolver)
    {
        _calendarRepository = calendarRepository;
        _calendarDayRepository = calendarDayRepository;
        _workingHourRepository = workingHourRepository;
        _settingRepository = settingRepository;
        _impactLogRepository = impactLogRepository;
        _auditLogRepository = auditLogRepository;
        _auditReviewNoteRepository = auditReviewNoteRepository;
        _academicYearRepository = academicYearRepository;
        _academicMediumRepository = academicMediumRepository;
        _calendarManager = calendarManager;
        _auditWriter = auditWriter;
        _roomConflictService = roomConflictService;
        _examTypeRepository = examTypeRepository;
        _examRepository = examRepository;
        _standardRepository = standardRepository;
        _educationMediumStageRepository = educationMediumStageRepository;
        _identityUserRepository = identityUserRepository;
        _auditReferenceResolver = auditReferenceResolver;
    }

    // ─── Calendar Setup CRUD ────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.View)]
    public async Task<PagedResultDto<AcademicCalendarDto>> GetCalendarsAsync(Guid? academicMediumId, CalendarStatus? status)
    {
        var query = await _calendarRepository.GetQueryableAsync();
        
        if (academicMediumId.HasValue)
        {
            query = query.Where(c => c.AcademicMediumId == academicMediumId.Value);
        }
        
        if (status.HasValue)
        {
            query = query.Where(c => c.Status == status.Value);
        }

        var items = await AsyncExecuter.ToListAsync(query.OrderByDescending(c => c.CreationTime).ThenByDescending(c => c.Id));
        
        var dtos = ObjectMapper.Map<List<AcademicCalendar>, List<AcademicCalendarDto>>(items);
        
        await PopulateCalendarStatisticsAsync(dtos);

        return new PagedResultDto<AcademicCalendarDto>(items.Count, dtos);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.View)]
    public async Task<AcademicCalendarDto> GetCalendarByIdAsync(Guid id)
    {
        var calendar = await _calendarRepository.GetAsync(id);
        var dto = ObjectMapper.Map<AcademicCalendar, AcademicCalendarDto>(calendar);
        
        await PopulateCalendarStatisticsAsync([dto]);
        
        return dto;
    }

    private async Task PopulateCalendarStatisticsAsync(IReadOnlyCollection<AcademicCalendarDto> calendars)
    {
        if (calendars.Count == 0) return;

        var calendarIds = calendars.Select(calendar => calendar.Id).ToList();
        var query = await _calendarDayRepository.GetQueryableAsync();
        var counts = await AsyncExecuter.ToListAsync(query
            .Where(day => calendarIds.Contains(day.AcademicCalendarId) && day.Status == CalendarDayStatus.Active)
            .GroupBy(day => new { day.AcademicCalendarId, day.DayType })
            .Select(group => new { group.Key.AcademicCalendarId, group.Key.DayType, Count = group.Count() }));
        var byCalendarAndType = counts.ToDictionary(row => (row.AcademicCalendarId, row.DayType), row => row.Count);

        foreach (var calendar in calendars)
        {
            calendar.TotalWorkingDays = byCalendarAndType.GetValueOrDefault((calendar.Id, DayType.WorkingDay));
            calendar.TotalHolidays = byCalendarAndType.GetValueOrDefault((calendar.Id, DayType.Holiday));
            calendar.TotalVacationDays = byCalendarAndType.GetValueOrDefault((calendar.Id, DayType.Vacation));
            calendar.TotalHalfDays = byCalendarAndType.GetValueOrDefault((calendar.Id, DayType.HalfDay));
            calendar.TotalEvents = byCalendarAndType.GetValueOrDefault((calendar.Id, DayType.Event));
            calendar.TotalExamDays = byCalendarAndType.GetValueOrDefault((calendar.Id, DayType.Exam));
            calendar.TotalPtmDays = byCalendarAndType.GetValueOrDefault((calendar.Id, DayType.PTM));
            calendar.TotalEmergencyClosures = byCalendarAndType.GetValueOrDefault((calendar.Id, DayType.EmergencyClosure));
        }
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.Add)]
    public async Task<AcademicCalendarDto> CreateCalendarAsync(CreateCalendarDto input)
    {
        await _academicMediumRepository.GetAsync(input.AcademicMediumId);
        var calendar = await _calendarManager.CreateAsync(
            input.AcademicMediumId,
            input.AcademicYearId,
            input.Name,
            input.StartDate.DateTime,
            input.EndDate.DateTime,
            input.Description,
            input.IsDefault
        );

        await _calendarRepository.InsertAsync(calendar);

        // Pre-populate weekends if setting weekend rule exists
        var settings = await _settingRepository.FirstOrDefaultAsync(s => s.AcademicMediumId == input.AcademicMediumId);
        if (settings != null)
        {
            await _calendarManager.GenerateWeekendDaysAsync(calendar, settings.WeekendRule);
            await _calendarRepository.UpdateAsync(calendar);
        }

        await _auditWriter.WriteAsync(
            calendar.Id,
            CalendarAuditAction.CalendarCreated,
            beforeJson: null,
            afterJson: System.Text.Json.JsonSerializer.Serialize(calendar),
            entityType: "Academic Calendar",
            entityName: calendar.Name,
            reason: "Calendar initial creation");

        return ObjectMapper.Map<AcademicCalendar, AcademicCalendarDto>(calendar);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.Edit)]
    public async Task<AcademicCalendarDto> UpdateCalendarAsync(Guid id, UpdateCalendarDto input)
    {
        var calendar = await _calendarRepository.GetAsync(id);
        var oldVal = System.Text.Json.JsonSerializer.Serialize(calendar);

        // Handle default switch
        if (input.IsDefault && !calendar.IsDefault)
        {
            var currentDefaults = await _calendarRepository.GetListAsync(c =>
                c.AcademicMediumId == calendar.AcademicMediumId && c.IsDefault);
            foreach (var def in currentDefaults)
            {
                def.UpdateInfo(def.Name, def.Description, false);
                await _calendarRepository.UpdateAsync(def);
            }
        }

        calendar.UpdateInfo(input.Name, input.Description, input.IsDefault);
        await _calendarRepository.UpdateAsync(calendar);

        await _auditWriter.WriteAsync(
            calendar.Id,
            CalendarAuditAction.CalendarUpdated,
            beforeJson: oldVal,
            afterJson: System.Text.Json.JsonSerializer.Serialize(calendar),
            entityType: "Academic Calendar",
            entityName: calendar.Name);

        return ObjectMapper.Map<AcademicCalendar, AcademicCalendarDto>(calendar);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.Delete)]
    public async Task DeleteCalendarAsync(Guid id)
    {
        var calendar = await _calendarRepository.GetAsync(id);
        if (calendar.Status == CalendarStatus.Published)
        {
            throw new UserFriendlyException("Cannot delete a published Academic Calendar. Archive it first.");
        }

        var oldVal = System.Text.Json.JsonSerializer.Serialize(calendar);
        await _calendarRepository.DeleteAsync(id);

        await _auditWriter.WriteAsync(
            calendar.Id,
            CalendarAuditAction.CalendarDeleted,
            beforeJson: oldVal,
            afterJson: null,
            entityType: "Academic Calendar",
            entityName: calendar.Name,
            reason: "Calendar deleted");
    }

    [UnitOfWork(true)]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.Edit)]
    public async Task<AcademicCalendarDto> PublishCalendarAsync(Guid id)
    {
        var calendar = await _calendarRepository.GetAsync(id);
        var oldVal = System.Text.Json.JsonSerializer.Serialize(calendar);

        var firstPublication = calendar.Status != CalendarStatus.Published;
        calendar.Publish(CurrentUser.Id ?? Guid.Empty);
        await _calendarRepository.UpdateAsync(calendar);
        if (firstPublication && CurrentTenant.Id.HasValue)
            await LazyServiceProvider.LazyGetRequiredService<AcademicCalendarPublicationNotification>().RecordAsync(calendar);

        await _auditWriter.WriteAsync(
            calendar.Id,
            CalendarAuditAction.CalendarPublished,
            beforeJson: oldVal,
            afterJson: System.Text.Json.JsonSerializer.Serialize(calendar),
            entityType: "Academic Calendar",
            entityName: calendar.Name);

        return ObjectMapper.Map<AcademicCalendar, AcademicCalendarDto>(calendar);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.Edit)]
    public async Task<AcademicCalendarDto> ArchiveCalendarAsync(Guid id)
    {
        var calendar = await _calendarRepository.GetAsync(id);
        var oldVal = System.Text.Json.JsonSerializer.Serialize(calendar);

        calendar.Archive();
        await _calendarRepository.UpdateAsync(calendar);

        await _auditWriter.WriteAsync(
            calendar.Id,
            CalendarAuditAction.CalendarArchived,
            beforeJson: oldVal,
            afterJson: System.Text.Json.JsonSerializer.Serialize(calendar),
            entityType: "Academic Calendar",
            entityName: calendar.Name);

        return ObjectMapper.Map<AcademicCalendar, AcademicCalendarDto>(calendar);
    }

    // ─── Calendar Days CRUD ─────────────────────────────────────────────────
}
