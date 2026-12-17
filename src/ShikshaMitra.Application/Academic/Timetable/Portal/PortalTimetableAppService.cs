using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Timetable.Settings.LectureSlots;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Timetable.Portal;

/// <summary>Owner/guardian reads use persisted student associations, never staff wildcard scope.</summary>
[Authorize]
[RemoteService(false)]
public class PortalTimetableAppService(
    StudentPortalAccessService portalAccess,
    PortalStudentContextReader contextReader,
    PortalElectivePreferenceReader electivePreferences,
    ITimetableRepository timetables,
    ILectureSlotConfigRepository configs,
    IRepository<Subject, Guid> subjects,
    IRepository<StudentElectiveSelection, Guid> electives,
    IRepository<Employee, Guid> teachers,
    IRepository<Room, Guid> rooms,
    IRepository<AcademicCalendar, Guid> calendars,
    IRepository<AcademicCalendarDay, Guid> calendarDays,
    IRepository<SubstitutionRequest, Guid> substitutions)
    : ApplicationService, IPortalTimetableAppService
{
    private const string InvalidContext = "Academic:PortalTimetable:InvalidContext";
    private static readonly TimeZoneInfo SchoolZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    public async Task<PortalTimetableContextDto> GetContextAsync(Guid? studentId = null, Guid? academicYearId = null)
    {
        var student = await ResolveStudentAsync(studentId);
        var result = (await contextReader.ReadAsync([student.Id], academicYearId))[student.Id];
        if (result.Error != null) throw result.Error;
        var context = result.Context!;
        if (context.Availability == "available" && context.CurrentAcademicYear != null)
        {
            var preferenceState = await electivePreferences.ReadAsync(student, context.CurrentAcademicYear.Id, scheduledGroupsOnly: true);
            context.Availability = preferenceState.Availability;
            context.Message = preferenceState.Message;
        }
        return context;
    }

    public async Task<PortalTimetableScheduleDto> GetScheduleAsync(PortalTimetableScheduleInput input)
    {
        // Validate again here for callers that bypass HTTP model binding.
        if (input.AcademicYearId == Guid.Empty || input.FromDate == default || input.ToDate == DateOnly.MaxValue || input.ToDate < input.FromDate ||
            input.ToDate.DayNumber - input.FromDate.DayNumber > 6)
            throw Invalid("Supply an academic year and a date range of at most seven days.");
        var context = await GetContextAsync(input.StudentId, input.AcademicYearId);
        var year = context.CurrentAcademicYear;
        if (year != null && (input.FromDate < year.StartDate || input.ToDate > year.EndDate))
            throw Invalid("The dates must be inside the enrolled academic year.");
        var result = new PortalTimetableScheduleDto { StudentId = context.Student.Id,
            AcademicYearId = input.AcademicYearId, FromDate = input.FromDate, ToDate = input.ToDate,
            Availability = context.Availability, Message = context.Message };
        for (var date = input.FromDate; date <= input.ToDate; date = date.AddDays(1))
            result.Days.Add(new() { Date = date, IsWorkingDay = context.WorkingDays.Contains(date.DayOfWeek.ToString().ToLowerInvariant()) });
        if (context.Availability != "available") return result;
        var standardId = context.Student.StandardId!.Value;
        var divisionId = context.Student.DivisionId!.Value;
        var timetable = await timetables.FindByStandardAndDivisionAsync(standardId, divisionId);
        if (timetable?.Status != TimetableStatus.Published) { result.Availability = "noPublishedTimetable"; return result; }
        var config = await configs.FindByStandardIdAsync(standardId);
        var requiredGroups = timetable.Slots.Where(x => x.ElectiveGroupId.HasValue)
            .Select(x => x.ElectiveGroupId!.Value).Distinct().ToArray();
        // Re-read the approval policy after loading the current timetable. A
        // schedule must not use the earlier context as a cached authorization.
        if (requiredGroups.Length > 0)
        {
            var preferenceState = await electivePreferences.ReadAsync(await ResolveStudentAsync(context.Student.Id), input.AcademicYearId, scheduledGroupsOnly: true);
            if (preferenceState.Availability != "available")
            {
                result.Availability = preferenceState.Availability;
                result.Message = preferenceState.Message;
                return result;
            }
        }
        var selections = await electives.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == context.Student.Id &&
            x.IsLocked && Enumerable.Contains(requiredGroups, x.ElectiveGroupId));
        var selected = selections.GroupBy(x => x.ElectiveGroupId).ToDictionary(x => x.Key, x => x.Select(s => s.SelectedSubjectId).Distinct().ToList());
        if (selected.Values.Any(x => x.Count != 1)) throw Invalid("The student's elective selections are ambiguous.");
        if (requiredGroups.Any(groupId => !selected.ContainsKey(groupId)))
        {
            // A school-side change between reads is conservative: never expose
            // periods using an unlocked, deleted or missing assignment.
            var preferenceState = await electivePreferences.ReadAsync(await ResolveStudentAsync(context.Student.Id), input.AcademicYearId, scheduledGroupsOnly: true);
            result.Availability = preferenceState.Availability == "available" ? "electiveSetupRequired" : preferenceState.Availability;
            result.Message = preferenceState.Message ?? "Please contact your school to review your elective assignments.";
            return result;
        }
        var subjectIds = timetable.Slots.SelectMany(x => x.Subjects).Select(x => x.SubjectId).Distinct().ToArray();
        var subjectMap = (await subjects.GetListAsync(x => Enumerable.Contains(subjectIds, x.Id))).ToDictionary(x => x.Id);
        var teacherIds = timetable.Slots.SelectMany(x => x.Subjects).Where(x => x.TeacherId.HasValue).Select(x => x.TeacherId!.Value).Distinct().ToArray();
        var teacherMap = (await teachers.GetListAsync(x => Enumerable.Contains(teacherIds, x.Id))).ToDictionary(x => x.Id);
        var roomIds = timetable.Slots.SelectMany(x => x.Subjects).Where(x => x.RoomId.HasValue).Select(x => x.RoomId!.Value).Distinct().ToArray();
        var roomMap = (await rooms.GetListAsync(x => Enumerable.Contains(roomIds, x.Id))).ToDictionary(x => x.Id);
        var student = await ResolveStudentAsync(context.Student.Id);
        var start = input.FromDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = input.ToDate.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var dayQuery = from day in await calendarDays.GetQueryableAsync()
                       join calendar in await calendars.GetQueryableAsync() on day.AcademicCalendarId equals calendar.Id
                       where day.TenantId == CurrentTenant.Id && calendar.TenantId == CurrentTenant.Id &&
                           calendar.Status == CalendarStatus.Published && calendar.AcademicMediumId == student.AcademicMediumId &&
                           (!calendar.AcademicYearId.HasValue || calendar.AcademicYearId == input.AcademicYearId) &&
                           day.Status == CalendarDayStatus.Active && day.Date >= start && day.Date < end &&
                           day.Date >= calendar.StartDate.Date && day.Date <= calendar.EndDate.Date &&
                           (day.AppliesToAll || day.StandardId == standardId && (!day.DivisionId.HasValue || day.DivisionId == divisionId))
                       select day;
        var days = await AsyncExecuter.ToListAsync(dayQuery);
        var changes = await substitutions.GetListAsync(x => x.TimetableId == timetable.Id && x.AcademicYearId == input.AcademicYearId &&
            x.StandardId == standardId && x.DivisionId == divisionId && x.Date >= start && x.Date < end &&
            x.SubstituteTeacherId.HasValue);
        foreach (var day in result.Days)
        {
            var exceptions = days.Where(x => DateOnly.FromDateTime(x.Date) == day.Date).ToList();
            var effectiveDay = EffectiveTimetableDay.Resolve(exceptions, day.IsWorkingDay, InvalidContext);
            day.IsWorkingDay = effectiveDay.IsWorkingDay;
            day.DayTitle = effectiveDay.Title;
            day.DayType = effectiveDay.Type ?? day.DayType;
            if (!day.IsWorkingDay) continue;
            var dayIndex = (int)EffectiveTimetableDay.Weekday(day.Date);
            var slots = timetable.Slots.Where(x => (int)x.Day == dayIndex).OrderBy(x => x.StartTime).ThenBy(x => x.Sequence);
            foreach (var slot in slots)
            {
                if (slot.EndTime <= slot.StartTime) throw Invalid("A timetable period has invalid start/end times.");
                if (slot.SlotType == SlotType.Break)
                {
                    day.Periods.Add(Break(slot.Id, slot.StartTime, slot.EndTime, slot.BreakType, day.Date));
                    continue;
                }
                var options = slot.Subjects.Where(x => !slot.ElectiveGroupId.HasValue ||
                    (selected.TryGetValue(slot.ElectiveGroupId.Value, out var choice) && choice.Contains(x.SubjectId))).ToList();
                if (options.Count > 1) throw Invalid("The timetable has multiple subjects for one student period.");
                foreach (var item in options)
                {
                    if (!subjectMap.TryGetValue(item.SubjectId, out var subject)) throw Invalid("A scheduled subject is unavailable.");
                    var period = new PortalTimetablePeriodDto { PeriodId = item.Id, TimetableSlotId = slot.Id, PeriodNumber = slot.Sequence,
                        Subject = new() { Id = subject.Id, Name = subject.Name, Color = subject.Color },
                        StartDateTime = At(day.Date, slot.StartTime), EndDateTime = At(day.Date, slot.EndTime) };
                    if (item.TeacherId.HasValue && teacherMap.TryGetValue(item.TeacherId.Value, out var teacher))
                        period.Teacher = new() { Id = teacher.Id, Name = teacher.EmployeeName };
                    if (item.RoomId.HasValue && roomMap.TryGetValue(item.RoomId.Value, out var room))
                        period.Room = new() { Id = room.Id, Name = room.RoomName };
                    var change = EffectiveTimetableDay.ConfirmedFullPeriod(changes.Where(duty =>
                        DateOnly.FromDateTime(duty.Date) == day.Date && EffectiveTimetableDay.IsForAssignment(duty, slot, item)),
                        slot, InvalidContext);
                    if (change != null)
                    {
                        period.ReplacementTeacher = new() { Id = change.SubstituteTeacherId!.Value, Name = change.SubstituteTeacherName ?? string.Empty };
                        if (change.AssignedRoomId.HasValue) period.Room = new() { Id = change.AssignedRoomId.Value, Name = change.AssignedRoomName ?? string.Empty };
                        period.Status = "substituted";
                    }
                    day.Periods.Add(period);
                }
            }
            // Breaks belong to the class slot configuration even when saved lesson slots omit them.
            foreach (var slot in config?.GetBreaksForDay(dayIndex) ?? [])
                if (!day.Periods.Any(x => x.StartDateTime == At(day.Date, slot.StartTime) && x.EndDateTime == At(day.Date, slot.EndTime)))
                    day.Periods.Add(Break(slot.Id, slot.StartTime, slot.EndTime, slot.BreakType, day.Date));
            day.Periods = day.Periods.OrderBy(x => x.StartDateTime).ThenBy(x => x.PeriodId).ToList();
            if (effectiveDay.Type == "halfDay")
                day.Periods.RemoveAll(period => !effectiveDay.Contains(
                    TimeOnly.FromTimeSpan(period.StartDateTime.TimeOfDay), TimeOnly.FromTimeSpan(period.EndDateTime.TimeOfDay)));
            foreach (var period in day.Periods)
                if (period.Status != "substituted") period.Status = SchoolNow() >= period.EndDateTime ? "completed" :
                    SchoolNow() >= period.StartDateTime ? "ongoing" : "scheduled";
        }
        return result;
    }

    private async Task<Student> ResolveStudentAsync(Guid? studentId)
    {
        return await portalAccess.ResolveStudentAsync(studentId);
    }

    private DateTimeOffset SchoolNow() => TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(Clock.Now, DateTimeKind.Utc)), SchoolZone);
    private static DateTimeOffset At(DateOnly date, TimeOnly time) => EffectiveTimetableDay.At(date, time);
    private static PortalTimetablePeriodDto Break(Guid id, TimeOnly start, TimeOnly end, BreakType? type, DateOnly date) => new()
    {
        PeriodId = id, PeriodType = "break", BreakType = type?.ToString().ToLowerInvariant(),
        Title = type == global::ShikshaMitra.Academic.Timetable.BreakType.Lunch ? "Lunch Break" : "Short Break",
        StartDateTime = At(date, start), EndDateTime = At(date, end)
    };
    private static BusinessException Invalid(string reason) => new BusinessException(InvalidContext).WithData("Reason", reason);
}
