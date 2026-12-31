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
    [UnitOfWork(true)]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.Edit)]
    public async Task<AcademicCalendarDayDto> UpdateCalendarDayAsync(Guid id, CreateCalendarDayDto input)
    {
        var day = await _calendarDayRepository.GetAsync(id);
        if (day.DayType == DayType.EmergencyClosure || input.DayType == DayType.EmergencyClosure)
            throw new UserFriendlyException("Update emergency closures through the emergency closure workflow.");
        var oldVal = System.Text.Json.JsonSerializer.Serialize(day);
        var calendar = await _calendarRepository.GetAsync(day.AcademicCalendarId);
        var details = NormalizeDayDetails(input);
        var resolved = await ResolveExamScheduleAsync(calendar, details, input.Date.DateTime.Date);
        details = resolved.Details;
        var targetDate = resolved.Date;
        await ValidateRoomAvailabilityAsync(details, targetDate, input.StandardId, input.DivisionId);

        if (input.DayType == DayType.Vacation)
        {
            return await UpdateVacationRangeAsync(day, input, calendar, targetDate);
        }

        await _calendarManager.ValidateDayRangeAsync(calendar, targetDate);

        // Sibling rows created together for a multi-class marker (same date, title, day type)
        var siblings = await _calendarDayRepository.GetListAsync(d =>
            d.AcademicCalendarId == day.AcademicCalendarId &&
            d.Date.Date == day.Date.Date &&
            d.Id != day.Id &&
            d.Status == CalendarDayStatus.Active &&
            !d.AppliesToAll &&
            d.Title == day.Title &&
            d.DayType == day.DayType);

        var targetStandardIds = input.AppliesToAll
            ? new List<Guid>()
            : input.StandardIds is { Count: > 0 }
                ? input.StandardIds.Distinct().ToList()
                : input.StandardId.HasValue
                    ? new List<Guid> { input.StandardId.Value }
                    : new List<Guid>();

        if (!input.AppliesToAll && targetStandardIds.Count == 0)
        {
            throw new UserFriendlyException("Select at least one class when the marker does not apply to all.");
        }

        // Division is only meaningful when the marker targets a single class
        var divisionId = !input.AppliesToAll && targetStandardIds.Count == 1 ? input.DivisionId : null;

        var group = new List<AcademicCalendarDay> { day };
        group.AddRange(siblings);
        var groupIds = group.Select(x => x.Id).ToHashSet();
        var eventBefore = calendar.Status == CalendarStatus.Published && day.DayType == input.DayType &&
            AcademicCalendarEventChangedSource.EventKeyFor(day.DayType) != null
            ? group.Select(AcademicCalendarEventMaterial.From).ToArray() : [];
        var savedRows = new List<AcademicCalendarDay>();
        var previousEventTitle = day.Title;

        if (input.AppliesToAll)
        {
            var duplicate = await _calendarDayRepository.FirstOrDefaultAsync(d =>
                d.AcademicCalendarId == day.AcademicCalendarId &&
                d.Date.Date == targetDate &&
                d.Status == CalendarDayStatus.Active &&
                !groupIds.Contains(d.Id));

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
                    !groupIds.Contains(d.Id) &&
                    (d.AppliesToAll || d.StandardId == standardId));

                if (duplicate != null)
                {
                    throw new UserFriendlyException($"A calendar day configuration already exists for {targetDate:yyyy-MM-dd}. Delete or update it instead.");
                }
            }
        }

        AcademicCalendarDay? resultDay = null;

        if (input.AppliesToAll)
        {
            foreach (var sibling in siblings)
            {
                await _calendarDayRepository.DeleteAsync(sibling.Id);
            }

            day.Update(
                targetDate,
                input.DayType,
                input.Title,
                input.Description,
                appliesToAll: true,
                standardId: null,
                divisionId: null,
                input.HolidayCategory,
                details.StartTime,
                details.EndTime,
                input.ChangeReason,
                venue: details.Venue,
                examTypeId: details.ExamTypeId,
                linkedExamId: details.LinkedExamId,
                examStartTime: details.ExamStartTime,
                examEndTime: details.ExamEndTime,
                ptmMode: details.PtmMode,
                roomId: details.RoomId,
                meetingLink: details.MeetingLink
            );
            await _calendarDayRepository.UpdateAsync(day);
            savedRows.Add(day);
            resultDay = day;
        }
        else
        {
            // Reconcile marker rows against the requested classes: keep rows whose class
            // is still selected, reassign or delete the rest, and add rows for new classes.
            var remaining = new List<Guid>(targetStandardIds);
            var unmatched = new List<AcademicCalendarDay>();
            foreach (var row in group)
            {
                if (row.StandardId.HasValue && remaining.Remove(row.StandardId.Value))
                {
                    row.Update(
                        targetDate,
                        input.DayType,
                        input.Title,
                        input.Description,
                        appliesToAll: false,
                        row.StandardId,
                        divisionId,
                        input.HolidayCategory,
                        details.StartTime,
                        details.EndTime,
                        input.ChangeReason,
                        venue: details.Venue,
                        examTypeId: details.ExamTypeId,
                        linkedExamId: details.LinkedExamId,
                        examStartTime: details.ExamStartTime,
                        examEndTime: details.ExamEndTime,
                        ptmMode: details.PtmMode,
                        roomId: details.RoomId,
                        meetingLink: details.MeetingLink
                    );
                    await _calendarDayRepository.UpdateAsync(row);
                    savedRows.Add(row);
                    resultDay ??= row;
                }
                else
                {
                    unmatched.Add(row);
                }
            }

            foreach (var row in unmatched)
            {
                if (remaining.Count > 0)
                {
                    var reassignedStandardId = remaining[0];
                    remaining.RemoveAt(0);
                    row.Update(
                        targetDate,
                        input.DayType,
                        input.Title,
                        input.Description,
                        appliesToAll: false,
                        reassignedStandardId,
                        divisionId,
                        input.HolidayCategory,
                        details.StartTime,
                        details.EndTime,
                        input.ChangeReason,
                        venue: details.Venue,
                        examTypeId: details.ExamTypeId,
                        linkedExamId: details.LinkedExamId,
                        examStartTime: details.ExamStartTime,
                        examEndTime: details.ExamEndTime,
                        ptmMode: details.PtmMode,
                        roomId: details.RoomId,
                        meetingLink: details.MeetingLink
                    );
                    await _calendarDayRepository.UpdateAsync(row);
                    savedRows.Add(row);
                    resultDay ??= row;
                }
                else
                {
                    await _calendarDayRepository.DeleteAsync(row.Id);
                }
            }

            foreach (var newStandardId in remaining)
            {
                var newDay = new AcademicCalendarDay(
                    GuidGenerator.Create(),
                    CurrentTenant.Id,
                    day.AcademicCalendarId,
                    targetDate,
                    input.DayType,
                    input.Title,
                    input.Description,
                    appliesToAll: false,
                    standardId: newStandardId,
                    divisionId: divisionId,
                    holidayCategory: input.HolidayCategory,
                    startTime: details.StartTime,
                    endTime: details.EndTime,
                    venue: details.Venue,
                    examTypeId: details.ExamTypeId,
                    linkedExamId: details.LinkedExamId,
                    examStartTime: details.ExamStartTime,
                    examEndTime: details.ExamEndTime,
                    ptmMode: details.PtmMode,
                    roomId: details.RoomId,
                    meetingLink: details.MeetingLink
                );
                await _calendarDayRepository.InsertAsync(newDay);
                savedRows.Add(newDay);
                resultDay ??= newDay;
            }
        }

        resultDay ??= day;

        await _auditWriter.WriteAsync(
            resultDay.AcademicCalendarId,
            CalendarAuditAction.DayUpdated,
            beforeJson: oldVal,
            afterJson: System.Text.Json.JsonSerializer.Serialize(resultDay),
            entityType: resultDay.DayType.ToString(),
            entityName: resultDay.Title,
            reason: input.ChangeReason,
            academicCalendarDayId: resultDay.Id);

        if (eventBefore.Length != 0)
            await LazyServiceProvider.LazyGetRequiredService<AcademicCalendarEventChangedNotification>()
                .RecordAsync(calendar, resultDay.Id, eventBefore, savedRows, previousEventTitle);

        return ObjectMapper.Map<AcademicCalendarDay, AcademicCalendarDayDto>(resultDay);
    }

    private async Task<AcademicCalendarDayDto> UpdateVacationRangeAsync(
        AcademicCalendarDay day,
        CreateCalendarDayDto input,
        AcademicCalendar calendar,
        DateTime startDate)
    {
        var endDate = (input.EndDate ?? input.Date).DateTime.Date;
        if (endDate < startDate)
        {
            throw new UserFriendlyException("Vacation end date cannot be before the start date.");
        }

        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            await _calendarManager.ValidateDayRangeAsync(calendar, date);
        }

        var targetStandardIds = input.AppliesToAll
            ? new List<Guid?> { null }
            : input.StandardIds is { Count: > 0 }
                ? input.StandardIds.Distinct().Select(id => (Guid?)id).ToList()
                : new List<Guid?> { input.StandardId };

        if (!input.AppliesToAll && targetStandardIds.All(id => !id.HasValue))
        {
            throw new UserFriendlyException("Select at least one class when the marker does not apply to all.");
        }

        var existingRows = await _calendarDayRepository.GetListAsync(d =>
            d.AcademicCalendarId == day.AcademicCalendarId &&
            d.Status == CalendarDayStatus.Active &&
            d.DayType == DayType.Vacation &&
            d.Title == day.Title &&
            (d.AppliesToAll == day.AppliesToAll) &&
            (day.AppliesToAll || d.StandardId == day.StandardId ||
                (input.StandardIds != null && d.StandardId.HasValue && input.StandardIds.Contains(d.StandardId.Value))));

        var previousTitle = day.Title;
        var vacationBefore = calendar.Status == CalendarStatus.Published && day.DayType == DayType.Vacation
            ? existingRows.Select(AcademicCalendarEventMaterial.From).ToArray() : [];
        var savedVacationRows = new List<AcademicCalendarDay>();
        var desired = new HashSet<(DateTime Date, Guid? StandardId)>();
        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            foreach (var standardId in targetStandardIds)
            {
                desired.Add((date, standardId));
            }
        }

        AcademicCalendarDay? resultDay = null;
        foreach (var existing in existingRows)
        {
            var key = (existing.Date.Date, existing.StandardId);
            if (!desired.Remove(key))
            {
                await _calendarDayRepository.DeleteAsync(existing.Id);
                continue;
            }

            existing.Update(
                existing.Date,
                DayType.Vacation,
                input.Title,
                input.Description,
                input.AppliesToAll,
                input.AppliesToAll ? null : existing.StandardId,
                input.AppliesToAll ? null : targetStandardIds.Count == 1 ? input.DivisionId : null,
                input.HolidayCategory,
                null,
                null,
                input.ChangeReason,
                venue: null,
                examTypeId: null,
                linkedExamId: null,
                examStartTime: null,
                examEndTime: null,
                ptmMode: null,
                roomId: null,
                meetingLink: null);
            await _calendarDayRepository.UpdateAsync(existing);
            savedVacationRows.Add(existing);
            resultDay ??= existing;
        }

        foreach (var (date, standardId) in desired)
        {
            var newDay = new AcademicCalendarDay(
                GuidGenerator.Create(),
                CurrentTenant.Id,
                day.AcademicCalendarId,
                date,
                DayType.Vacation,
                input.Title,
                input.Description,
                input.AppliesToAll,
                standardId,
                input.AppliesToAll || targetStandardIds.Count != 1 ? null : input.DivisionId,
                input.HolidayCategory);
            await _calendarDayRepository.InsertAsync(newDay);
            savedVacationRows.Add(newDay);
            resultDay ??= newDay;
        }

        resultDay ??= day;
        await _auditWriter.WriteAsync(
            day.AcademicCalendarId,
            CalendarAuditAction.DayUpdated,
            beforeJson: null,
            afterJson: System.Text.Json.JsonSerializer.Serialize(resultDay),
            entityType: resultDay.DayType.ToString(),
            entityName: resultDay.Title,
            reason: input.ChangeReason,
            academicCalendarDayId: resultDay.Id);

        if (vacationBefore.Length != 0)
            await LazyServiceProvider.LazyGetRequiredService<AcademicCalendarEventChangedNotification>()
                .RecordAsync(calendar, resultDay.Id, vacationBefore, savedVacationRows, previousTitle);

        var result = ObjectMapper.Map<AcademicCalendarDay, AcademicCalendarDayDto>(resultDay);
        result.EndDate = endDate;
        return result;
    }

    [UnitOfWork(isTransactional: true)]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.Delete)]
    public async Task DeleteCalendarDayAsync(Guid id)
    {
        var day = await _calendarDayRepository.GetAsync(id);
        var oldVal = System.Text.Json.JsonSerializer.Serialize(day);

        await _calendarDayRepository.DeleteAsync(id);

        await _auditWriter.WriteAsync(
            day.AcademicCalendarId,
            CalendarAuditAction.DayDeleted,
            beforeJson: oldVal,
            afterJson: null,
            entityType: day.DayType.ToString(),
            entityName: day.Title,
            reason: "Day configuration deleted",
            academicCalendarDayId: day.Id);

        if (day.DayType == DayType.Event && day.Status == CalendarDayStatus.Active)
            await LazyServiceProvider.LazyGetRequiredService<AcademicCalendarEventCancelledNotification>().RecordAsync(day);
    }

    // ─── Working Hours ──────────────────────────────────────────────────────
}
