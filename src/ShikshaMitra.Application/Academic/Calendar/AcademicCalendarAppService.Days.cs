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
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.View)]
    public async Task<List<AcademicCalendarDayDto>> GetResolvedCalendarDaysAsync(Guid academicMediumId, DateOnly date)
    {
        var day = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var query = await _calendarRepository.GetQueryableAsync();
        var calendarId = await AsyncExecuter.FirstOrDefaultAsync(query
            .Where(calendar => calendar.AcademicMediumId == academicMediumId &&
                calendar.Status != CalendarStatus.Archived &&
                calendar.StartDate.Date <= day && calendar.EndDate.Date >= day)
            .OrderByDescending(calendar => calendar.Status == CalendarStatus.Published)
            .ThenByDescending(calendar => calendar.Status != CalendarStatus.Published && calendar.IsDefault)
            .ThenByDescending(calendar => calendar.CreationTime)
            .ThenByDescending(calendar => calendar.Id)
            .Select(calendar => (Guid?)calendar.Id));

        return calendarId.HasValue
            ? await GetCalendarDaysAsync(calendarId.Value, null, date.Month, date.Year)
            : [];
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.View)]
    public async Task<List<AcademicCalendarDayDto>> GetCalendarDaysAsync(Guid calendarId, DayType? dayType, int? month, int? year)
    {
        var query = await _calendarDayRepository.GetQueryableAsync();
        query = query.Where(d => d.AcademicCalendarId == calendarId && d.Status == CalendarDayStatus.Active);

        if (dayType.HasValue)
        {
            query = query.Where(d => d.DayType == dayType.Value);
        }

        var allItems = await AsyncExecuter.ToListAsync(query);
        var rangeEnds = new Dictionary<Guid, DateTime?>();
        foreach (var group in allItems
                     .Where(d => d.DayType == DayType.Vacation)
                     .GroupBy(d => new { d.AcademicCalendarId, d.DayType, d.Title, d.AppliesToAll, d.StandardId, d.DivisionId }))
        {
            var orderedDays = group.OrderBy(d => d.Date).ToList();
            var rangeStartIndex = 0;
            for (var index = 1; index <= orderedDays.Count; index++)
            {
                var isSameRange = index < orderedDays.Count &&
                                  orderedDays[index].Date.Date == orderedDays[index - 1].Date.Date.AddDays(1);
                if (isSameRange)
                {
                    continue;
                }

                var rangeEnd = orderedDays[index - 1].Date.Date;
                for (var rangeIndex = rangeStartIndex; rangeIndex < index; rangeIndex++)
                {
                    rangeEnds[orderedDays[rangeIndex].Id] = rangeEnd;
                }

                rangeStartIndex = index;
            }
        }

        var items = allItems;

        if (month.HasValue)
        {
            items = items.Where(d => d.Date.Month == month.Value).ToList();
        }

        if (year.HasValue)
        {
            items = items.Where(d => d.Date.Year == year.Value).ToList();
        }

        var result = ObjectMapper.Map<List<AcademicCalendarDay>, List<AcademicCalendarDayDto>>(items.OrderBy(d => d.Date).ToList());
        foreach (var dto in result)
        {
            if (rangeEnds.TryGetValue(dto.Id, out var endDate))
            {
                dto.EndDate = endDate;
            }
        }

		await HydrateCalendarDayReferencesAsync(result);

        return result;
    }

	private async Task HydrateCalendarDayReferencesAsync(List<AcademicCalendarDayDto> days)
	{
		var examIds = new HashSet<Guid>();
		foreach (var day in days.Where(day => day.DayType == DayType.Exam))
		{
			if (day.LinkedExamId.HasValue)
			{
				examIds.Add(day.LinkedExamId.Value);
			}
			else if (TryGetSyncedExamId(day.Description, out var syncedExamId))
			{
				day.LinkedExamId = syncedExamId;
				examIds.Add(syncedExamId);
			}
		}

		List<Exam> exams = examIds.Count == 0
			? []
			: await _examRepository.GetListAsync(exam => examIds.Contains(exam.Id));
		var examsById = exams.ToDictionary(exam => exam.Id);

		foreach (var day in days.Where(day => day.LinkedExamId.HasValue))
		{
			if (!examsById.TryGetValue(day.LinkedExamId!.Value, out var exam))
			{
				continue;
			}

			day.LinkedExamName = exam.ExamName;
			day.ExamTypeId ??= exam.ExamTypeId;
			day.StandardId ??= exam.StandardId;
		}

		var examTypeIds = days.Where(day => day.ExamTypeId.HasValue)
			.Select(day => day.ExamTypeId!.Value)
			.Distinct()
			.ToList();
		List<ExamType> examTypes = examTypeIds.Count == 0
			? []
			: await _examTypeRepository.GetListAsync(examType => examTypeIds.Contains(examType.Id));
		var examTypeNamesById = examTypes.ToDictionary(examType => examType.Id, examType => examType.Name);

		var standardIds = days.Where(day => day.StandardId.HasValue)
			.Select(day => day.StandardId!.Value)
			.Distinct()
			.ToList();
		List<Standard> standards = standardIds.Count == 0
			? []
			: await _standardRepository.GetListAsync(standard => standardIds.Contains(standard.Id));
		var standardNamesById = standards.ToDictionary(standard => standard.Id, standard => standard.Name);

		foreach (var day in days)
		{
			if (day.ExamTypeId.HasValue && examTypeNamesById.TryGetValue(day.ExamTypeId.Value, out var examTypeName))
			{
				day.ExamTypeName = examTypeName;
			}

			if (day.StandardId.HasValue && standardNamesById.TryGetValue(day.StandardId.Value, out var standardName))
			{
				day.StandardName = standardName;
			}
		}
	}

	private static bool TryGetSyncedExamId(string? description, out Guid examId)
	{
		examId = Guid.Empty;
		if (string.IsNullOrWhiteSpace(description) ||
			!description.StartsWith(AcademicCalendarConsts.ExamSyncDescriptionPrefix, StringComparison.Ordinal))
		{
			return false;
		}

		return Guid.TryParse(
			description[AcademicCalendarConsts.ExamSyncDescriptionPrefix.Length..].Trim(),
			out examId);
	}

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.Add)]
    public async Task<AcademicCalendarDayDto> CreateCalendarDayAsync(Guid calendarId, CreateCalendarDayDto input)
    {
        return await CreateCalendarDayAsync(calendarId, input, null);
    }

    private async Task<AcademicCalendarDayDto> CreateCalendarDayAsync(
        Guid calendarId, CreateCalendarDayDto input, AcademicCalendarAuditWriter.ActorSnapshot? actor)
    {
        var calendar = await _calendarRepository.GetAsync(calendarId);
        if (input.DayType == DayType.EmergencyClosure)
            throw new UserFriendlyException("Declare emergency closures through the emergency closure workflow.");
        var details = NormalizeDayDetails(input);
        var resolved = await ResolveExamScheduleAsync(calendar, details, input.Date.DateTime.Date);
        details = resolved.Details;
        await ValidateRoomAvailabilityAsync(details, resolved.Date, input.StandardId, input.DivisionId);
        var startDate = resolved.Date;
        var endDate = input.DayType == DayType.Vacation
            ? (input.EndDate ?? input.Date).DateTime.Date
            : startDate;

        if (endDate < startDate)
        {
            throw new UserFriendlyException("Vacation end date cannot be before the start date.");
        }

        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            await _calendarManager.ValidateDayRangeAsync(calendar, date);
        }

        // One row per targeted class; a single null entry means the marker applies to all
        var targetStandardIds = input.AppliesToAll
            ? new List<Guid?> { null }
            : input.StandardIds is { Count: > 0 }
                ? input.StandardIds.Select(s => (Guid?)s).Distinct().ToList()
                : new List<Guid?> { input.StandardId };

        // Division is only meaningful when the marker targets a single class
        var divisionId = !input.AppliesToAll && targetStandardIds.Count == 1 ? input.DivisionId : null;

        var lastInstant = endDate.AddTicks(TimeSpan.TicksPerDay - 1);
        var existingDays = await _calendarDayRepository.GetQueryableAsync();
        var duplicateDates = (await AsyncExecuter.ToListAsync(existingDays
            .Where(day => day.AcademicCalendarId == calendarId &&
                day.Date >= startDate && day.Date <= lastInstant &&
                day.Status == CalendarDayStatus.Active &&
                (input.AppliesToAll || day.AppliesToAll || Enumerable.Contains(targetStandardIds, day.StandardId)))
            .Select(day => day.Date.Date).Distinct())).ToHashSet();

        foreach (var date in EnumerateDates(startDate, endDate))
        {
            if (duplicateDates.Contains(date))
            {
                throw new UserFriendlyException($"A calendar day configuration already exists for {date:yyyy-MM-dd}. Delete or update it instead.");
            }
        }

        actor ??= await _auditWriter.CaptureActorAsync();
        AcademicCalendarDay? firstDay = null;
        foreach (var date in EnumerateDates(startDate, endDate))
        {
            foreach (var standardId in targetStandardIds)
            {
                var dayId = GuidGenerator.Create();
                var day = new AcademicCalendarDay(
                    dayId,
                    CurrentTenant.Id,
                    calendarId,
                    date,
                    input.DayType,
                    input.Title,
                    input.Description,
                    input.AppliesToAll,
                    standardId,
                    divisionId,
                    input.HolidayCategory,
                    details.StartTime,
                    details.EndTime,
                    venue: details.Venue,
                    examTypeId: details.ExamTypeId,
                    linkedExamId: details.LinkedExamId,
                    examStartTime: details.ExamStartTime,
                    examEndTime: details.ExamEndTime,
                    ptmMode: details.PtmMode,
                    roomId: details.RoomId,
                    meetingLink: details.MeetingLink
                );

                await _calendarDayRepository.InsertAsync(day);
                firstDay ??= day;

                // Generate impact logs only when the calendar is already published (nothing to
                // reschedule for a draft), but audit the change regardless of publish status.
                if (calendar.Status == CalendarStatus.Published)
                {
                    var impacts = await _calendarManager.ScanImpactsAsync(day);
                    foreach (var imp in impacts)
                    {
                        await _impactLogRepository.InsertAsync(imp);
                    }
                }

                await _auditWriter.WriteAsync(
                    calendarId,
                    CalendarAuditAction.DayAdded,
                    beforeJson: null,
                    afterJson: System.Text.Json.JsonSerializer.Serialize(day),
                    entityType: day.DayType.ToString(),
                    entityName: day.Title,
                    reason: input.ChangeReason,
                    academicCalendarDayId: day.Id,
                    actor: actor);
            }
        }

        var result = ObjectMapper.Map<AcademicCalendarDay, AcademicCalendarDayDto>(firstDay!);
        result.EndDate = input.DayType == DayType.Vacation ? endDate : null;
        return result;
    }

    private static CalendarDayDetails NormalizeDayDetails(CreateCalendarDayDto input)
    {
        var dayType = input.DayType;

        if (dayType is DayType.Event or DayType.HalfDay or DayType.PTM)
        {
            if (dayType == DayType.HalfDay && (!input.StartTime.HasValue || !input.EndTime.HasValue))
            {
                throw new UserFriendlyException("Both start time and end time are required for a half day.");
            }

            if (input.StartTime.HasValue && input.EndTime.HasValue && input.EndTime <= input.StartTime)
            {
                throw new UserFriendlyException("End time must be later than start time.");
            }
        }

        if (dayType == DayType.Exam)
        {
            if (!input.ExamTypeId.HasValue || input.ExamTypeId == Guid.Empty)
            {
                throw new UserFriendlyException("Exam type is required for an exam day.");
            }

            if (!input.LinkedExamId.HasValue)
            {
                return new CalendarDayDetails(null, null, null, input.ExamTypeId, null, null, null, null, null, null);
            }

            return new CalendarDayDetails(null, null, null, input.ExamTypeId, input.LinkedExamId, null, null, null, null, null);
        }

        if (dayType == DayType.PTM)
        {
            if (string.IsNullOrWhiteSpace(input.PtmMode))
            {
                throw new UserFriendlyException("PTM mode is required.");
            }

            var mode = input.PtmMode.Trim();
            var supportsRoom = mode is "inPerson" or "hybrid";
            var supportsMeetingLink = mode is "online" or "hybrid";
            if (!supportsRoom && !supportsMeetingLink)
            {
                throw new UserFriendlyException("PTM mode must be inPerson, online, or hybrid.");
            }

            if (supportsRoom && (!input.RoomId.HasValue || input.RoomId == Guid.Empty))
            {
                throw new UserFriendlyException("Room is required for an in-person PTM.");
            }

            if (supportsMeetingLink && string.IsNullOrWhiteSpace(input.MeetingLink))
            {
                throw new UserFriendlyException("Meeting link is required for an online PTM.");
            }

            return new CalendarDayDetails(null, input.StartTime, input.EndTime, null, null, null, null, mode, input.RoomId, input.MeetingLink);
        }

        return new CalendarDayDetails(
            dayType == DayType.Event ? input.Venue : null,
            dayType is DayType.Event or DayType.HalfDay ? input.StartTime : null,
            dayType is DayType.Event or DayType.HalfDay ? input.EndTime : null,
            null, null, null, null, null, null, null);
    }

    private sealed record CalendarDayDetails(
        string? Venue,
        TimeSpan? StartTime,
        TimeSpan? EndTime,
        Guid? ExamTypeId,
        Guid? LinkedExamId,
        TimeSpan? ExamStartTime,
        TimeSpan? ExamEndTime,
        string? PtmMode,
        Guid? RoomId,
        string? MeetingLink);

    private async Task<(CalendarDayDetails Details, DateTime Date)> ResolveExamScheduleAsync(
        AcademicCalendar calendar,
        CalendarDayDetails details,
        DateTime requestedDate)
    {
        var exam = await ValidateExamReferencesAsync(calendar, details);
        if (exam == null)
        {
            return (details, requestedDate);
        }

        var scheduledSubject = exam.ExamSubjects
            .Where(subject => subject.ExamDate.HasValue)
            .OrderBy(subject => subject.ExamDate)
            .FirstOrDefault();

        if (scheduledSubject?.ExamDate == null ||
            !scheduledSubject.StartTime.HasValue ||
            !scheduledSubject.EndTime.HasValue)
        {
            throw new UserFriendlyException("The selected exam does not have a complete scheduled date and time.");
        }

        if (scheduledSubject.EndTime <= scheduledSubject.StartTime)
        {
            throw new UserFriendlyException("The selected exam has an invalid schedule: end time must be later than start time.");
        }

        return (
            details with
            {
                ExamStartTime = scheduledSubject.StartTime.Value.TimeOfDay,
                ExamEndTime = scheduledSubject.EndTime.Value.TimeOfDay
            },
            scheduledSubject.ExamDate.Value.Date);
    }

    private async Task ValidateRoomAvailabilityAsync(
        CalendarDayDetails details,
        DateTime date,
        Guid? standardId,
        Guid? divisionId)
    {
        if (!details.RoomId.HasValue || !details.StartTime.HasValue || !details.EndTime.HasValue)
        {
            return;
        }

        var conflict = await _roomConflictService.CheckConflictsAsync(
            details.RoomId.Value,
            date,
            details.StartTime.Value,
            details.EndTime.Value,
            standardId: standardId,
            divisionId: divisionId);

        if (conflict.OverallSeverity == "critical")
        {
            var message = conflict.Conflicts.FirstOrDefault()?.Message
                ?? "The selected room is not available for this time.";
            throw new UserFriendlyException(message);
        }
    }

    private async Task<Exam?> ValidateExamReferencesAsync(AcademicCalendar calendar, CalendarDayDetails details)
    {
        if (!details.ExamTypeId.HasValue)
        {
            return null;
        }

        var examType = await _examTypeRepository.GetAsync(details.ExamTypeId.Value);
        if (examType.AcademicMediumId != calendar.AcademicMediumId)
        {
            throw new UserFriendlyException("The selected exam type does not belong to this academic medium.");
        }

        if (!details.LinkedExamId.HasValue)
        {
            return null;
        }

        var exam = await _examRepository.GetAsync(details.LinkedExamId.Value, includeDetails: true);
        var standard = await _standardRepository.GetAsync(exam.StandardId);
        var stage = await _educationMediumStageRepository.GetAsync(standard.EducationMediumStageId);
        if (stage.EducationMediumId != calendar.AcademicMediumId)
        {
            throw new UserFriendlyException("The selected exam does not belong to this academic medium.");
        }

        return exam;
    }

    private static IEnumerable<DateTime> EnumerateDates(DateTime startDate, DateTime endDate)
    {
        for (var date = startDate.Date; date <= endDate.Date; date = date.AddDays(1))
        {
            yield return date;
        }
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.Add)]
    public async Task<List<AcademicCalendarDayDto>> CreateCalendarDaysBulkAsync(Guid calendarId, CreateCalendarDaysBulkDto input)
    {
        var result = new List<AcademicCalendarDayDto>();
        var actor = input.Days.Count == 0 ? null : await _auditWriter.CaptureActorAsync();
        foreach (var item in input.Days)
        {
            var day = await CreateCalendarDayAsync(calendarId, item, actor);
            result.Add(day);
        }
        return result;
    }
}
