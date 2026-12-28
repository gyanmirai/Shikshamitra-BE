using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Dashboard;
using ShikshaMitra.Academic.Timetable.Settings.LectureSlots;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Timetable.Timetables;

[RemoteService(false)]
public class DailyTimetableReader(
    IUserScopeAccessService scopes,
    IRepository<AcademicYear, Guid> years,
    IRepository<EducationBoard, Guid> boards,
    IRepository<EducationMedium, Guid> mediums,
    IRepository<EducationMediumStage, Guid> stages,
    IRepository<Standard, Guid> standards,
    IRepository<Division, Guid> divisions,
    ITimetableRepository timetables,
    ILectureSlotConfigRepository configs,
    IRepository<AcademicCalendar, Guid> calendars,
    IRepository<AcademicCalendarDay, Guid> days,
    IRepository<SubstitutionRequest, Guid> substitutions,
    IRepository<TeacherAvailability, Guid> availability,
    IRepository<Subject, Guid> subjects,
    IRepository<Employee, Guid> employees,
    IRepository<Room, Guid> rooms,
    AttendanceAvailabilityWindowResolver attendanceWindows,
    DailyTimetableLeaveCoverage leaveCoverage) : ApplicationService
{
    internal async Task<PagedResultDto<DailyTimetableRowDto>> ReadAsync(DailyTimetableInput input, Guid tenantId)
    {
        var allowed = await ResolveDivisionsAsync(input, tenantId);
        var pageSize = Math.Clamp(input.MaxResultCount, 1, 50);
        var skip = Math.Max(input.SkipCount, 0);
        if (input.TeacherId is not Guid teacherId)
        {
            var page = allowed.Skip(skip).Take(pageSize).ToList();
            return new(allowed.Count, await leaveCoverage.ApplyAsync(await ReadRowsAsync(input, tenantId, page), input.Date));
        }

        var matchingRows = await ReadTeacherRowsAsync(input, tenantId, teacherId, allowed,
            period => period.OriginalTeacherId == teacherId || period.EffectiveTeacherId == teacherId);
        return new(matchingRows.Count, await leaveCoverage.ApplyAsync(matchingRows.Skip(skip).Take(pageSize).ToList(), input.Date));
    }

    internal async Task<List<DailyTimetableRowDto>> ReadResponsibleTeacherAsync(
        DailyTimetableInput input, Guid tenantId, Guid teacherId)
    {
        var allowed = await ResolveDivisionsAsync(input, tenantId);
        return await ReadTeacherRowsAsync(input, tenantId, teacherId, allowed,
            period => period.EffectiveTeacherId == teacherId &&
                period.CoverageStatus is "scheduled" or "awaitingAcknowledgement" or "substituted");
    }

    internal async Task<List<DailyTimetableRowDto>> ReadLessonLogHeatmapAsync(DailyTimetableInput input, Guid tenantId)
    {
        var allowed = await ResolveDivisionsAsync(input, tenantId);
        return await ReadRowsAsync(input, tenantId, allowed, includeRooms: false);
    }

    private async Task<List<DivisionRow>> ResolveDivisionsAsync(DailyTimetableInput input, Guid tenantId)
    {
        var yearId = input.AcademicYearId;
        var mediumId = input.AcademicMediumId;
        var date = input.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        if (input.Date == default || input.Date == DateOnly.MaxValue || yearId == Guid.Empty || mediumId == Guid.Empty)
            throw new UserFriendlyException("Select a school date, academic year and medium.");

        var scope = await scopes.GetCurrentUserScopeAsync();
        if (scope.TenantId != tenantId || !(scope.HasAcademicYearWideScope(yearId) || scope.AcademicYearIds.Contains(yearId)))
            throw new AbpAuthorizationException();

        var context = from medium in await mediums.GetQueryableAsync()
                      join board in await boards.GetQueryableAsync() on medium.EducationBoardId equals board.Id
                      join year in await years.GetQueryableAsync() on board.AcademicYearId equals year.Id
                      where medium.TenantId == tenantId && board.TenantId == tenantId && year.TenantId == tenantId &&
                          medium.Id == mediumId && year.Id == yearId && year.StartDate < date.AddDays(1) && year.EndDate >= date
                      select board.Id;
        var boardId = await AsyncExecuter.FirstOrDefaultAsync(context);
        if (boardId == Guid.Empty)
            throw new UserFriendlyException("Select a date within the academic year for this medium.");

        var divisionQuery = from division in await divisions.GetQueryableAsync()
                            join standard in await standards.GetQueryableAsync() on division.StandardId equals standard.Id
                            join stage in await stages.GetQueryableAsync() on standard.EducationMediumStageId equals stage.Id
                            where division.TenantId == tenantId && standard.TenantId == tenantId && stage.TenantId == tenantId &&
                                stage.EducationMediumId == mediumId &&
                                (!input.StandardId.HasValue || standard.Id == input.StandardId) &&
                                (!input.DivisionId.HasValue || division.Id == input.DivisionId)
                            orderby standard.SortOrder, standard.Name, standard.Id, division.SortOrder, division.Name, division.Id
                            select new DivisionRow(standard.Id, standard.Name, division.Id, division.Name, stage.Id);
        var inMedium = await AsyncExecuter.ToListAsync(divisionQuery);
        var allowed = inMedium.Where(row => AcademicInsightsScopePolicy.CanReadDivision(scope, yearId, boardId,
            mediumId, row.StageId, row.StandardId, row.DivisionId)).ToList();
        if (allowed.Count == 0 && (input.DivisionId.HasValue || input.StandardId.HasValue ||
            !AcademicInsightsScopePolicy.HasWholeMedium(scope, yearId, boardId, mediumId)))
            throw new AbpAuthorizationException();

        return allowed;
    }

    private async Task<List<DailyTimetableRowDto>> ReadTeacherRowsAsync(DailyTimetableInput input, Guid tenantId, Guid teacherId,
        IReadOnlyCollection<DivisionRow> allowed, Func<DailyTimetablePeriodDto, bool> includePeriod)
    {
        if (allowed.Count == 0) return [];
        var candidates = await ReadTeacherDivisionIdsAsync(input, tenantId, SchoolMidnight(input.Date), teacherId, allowed);
        var candidateRows = allowed.Where(row => candidates.Contains(row.DivisionId)).ToList();
        return (await ReadRowsAsync(input, tenantId, candidateRows))
            .Select(row => row with { Periods = row.Periods.Where(includePeriod).ToList() })
            .Where(row => row.Periods.Count > 0).ToList();
    }

    private static DateTime SchoolMidnight(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    private async Task<HashSet<Guid>> ReadTeacherDivisionIdsAsync(DailyTimetableInput input, Guid tenantId, DateTime date,
        Guid teacherId, IReadOnlyCollection<DivisionRow> allowed)
    {
        var ids = allowed.Select(row => row.DivisionId).ToArray();
        var weekday = EffectiveTimetableDay.Weekday(input.Date);
        var legacyTeacherId = await AsyncExecuter.FirstOrDefaultAsync((await employees.GetQueryableAsync())
            .Where(employee => employee.TenantId == tenantId && employee.Id == teacherId).Select(employee => employee.UserId));
        var schedules = await timetables.GetQueryableAsync();
        var scheduled = (await MatchDivisionsAsync(schedules, tenantId, ids)).Where(timetable =>
            timetable.Slots.Any(slot => slot.Day == weekday && slot.Subjects.Any(subject => subject.TeacherId == teacherId ||
                legacyTeacherId.HasValue && subject.TeacherId == legacyTeacherId)))
            .Select(timetable => timetable.DivisionId);
        var covering = (await substitutions.GetQueryableAsync()).Where(duty => duty.TenantId == tenantId &&
            duty.AcademicYearId == input.AcademicYearId && duty.Date == date && duty.SubstituteTeacherId == teacherId &&
            duty.DivisionId.HasValue && Enumerable.Contains(ids, duty.DivisionId.Value)).Select(duty => duty.DivisionId!.Value);
        return (await AsyncExecuter.ToListAsync(scheduled.Union(covering))).ToHashSet();
    }

    private async Task<List<DailyTimetableRowDto>> ReadRowsAsync(DailyTimetableInput input, Guid tenantId,
        IReadOnlyCollection<DivisionRow> rows, bool includeRooms = true)
    {
        if (rows.Count == 0) return [];

        var date = SchoolMidnight(input.Date);
        var divisionIds = rows.Select(row => row.DivisionId).ToArray();
        var standardIds = rows.Select(row => row.StandardId).Distinct().ToArray();
        var scheduleQuery = await MatchDivisionsAsync(await timetables.WithDetailsAsync(), tenantId, divisionIds);
        var schedules = await AsyncExecuter.ToListAsync(scheduleQuery);
        var schedulesByDivision = schedules.ToDictionary(timetable => timetable.DivisionId);
        var configurations = (await AsyncExecuter.ToListAsync((await configs.WithDetailsAsync()).Where(config =>
            config.TenantId == tenantId && Enumerable.Contains(standardIds, config.StandardId))))
            .ToDictionary(config => config.StandardId);
        var calendarQuery = (await calendars.GetQueryableAsync()).Where(calendar => calendar.TenantId == tenantId &&
            calendar.Status == CalendarStatus.Published &&
            (!calendar.AcademicYearId.HasValue || calendar.AcademicYearId == input.AcademicYearId) &&
            calendar.AcademicMediumId == input.AcademicMediumId &&
            calendar.StartDate < date.AddDays(1) && calendar.EndDate >= date).Select(calendar => calendar.Id);
        var exceptions = await AsyncExecuter.ToListAsync((await days.GetQueryableAsync()).Where(day =>
            day.TenantId == tenantId && day.Status == CalendarDayStatus.Active && day.Date == date &&
            calendarQuery.Contains(day.AcademicCalendarId) &&
            (day.AppliesToAll || day.StandardId.HasValue && Enumerable.Contains(standardIds, day.StandardId.Value) &&
                (!day.DivisionId.HasValue || Enumerable.Contains(divisionIds, day.DivisionId.Value)))));
        var timetableIds = schedules.Select(timetable => timetable.Id).ToArray();
        var duties = (await substitutions.GetListAsync(duty => duty.TenantId == tenantId && duty.Date == date &&
            duty.AcademicYearId == input.AcademicYearId && duty.TimetableId.HasValue &&
            Enumerable.Contains(timetableIds, duty.TimetableId.Value) && duty.Status != SubstitutionStatus.Cancelled &&
            duty.Status != SubstitutionStatus.Rejected && duty.Status != SubstitutionStatus.Expired))
            .ToLookup(duty => (duty.TimetableId, duty.StandardId, duty.DivisionId, duty.TimetableSlotSubjectId));

        var weekday = EffectiveTimetableDay.Weekday(input.Date);
        var assignments = schedules.SelectMany(timetable => timetable.Slots.Where(slot => slot.Day == weekday))
            .SelectMany(slot => slot.Subjects).ToList();
        var subjectIds = assignments.Select(subject => subject.SubjectId).Distinct().ToArray();
        var teacherIds = assignments.Where(subject => subject.TeacherId.HasValue).Select(subject => subject.TeacherId!.Value).Distinct().ToArray();
        var roomIds = assignments.Where(subject => subject.RoomId.HasValue).Select(subject => subject.RoomId!.Value).Distinct().ToArray();
        var subjectNames = (await subjects.GetListAsync(subject => subject.TenantId == tenantId && Enumerable.Contains(subjectIds, subject.Id)))
            .ToDictionary(subject => subject.Id, subject => subject.Name);
        var staff = await employees.GetListAsync(employee => employee.TenantId == tenantId &&
            (Enumerable.Contains(teacherIds, employee.Id) || employee.UserId.HasValue && Enumerable.Contains(teacherIds, employee.UserId.Value)));
        var employeeRefs = staff.SelectMany(employee => new Guid?[] { employee.Id, employee.UserId }
            .Where(id => id.HasValue).Select(id => (Id: id!.Value, Employee: employee)))
            .ToLookup(reference => reference.Id, reference => reference.Employee);
        var roomNames = includeRooms
            ? (await rooms.GetListAsync(room => room.TenantId == tenantId && Enumerable.Contains(roomIds, room.Id)))
                .ToDictionary(room => room.Id, room => room.RoomName)
            : null;
        var unavailable = await ReadUnavailableAsync(input, tenantId, date, teacherIds, staff);

        return rows.Select(row =>
        {
            schedulesByDivision.TryGetValue(row.DivisionId, out var schedule);
            configurations.TryGetValue(row.StandardId, out var config);
            return BuildRow(row, schedule, config);
        }).ToList();

        DailyTimetableRowDto BuildRow(DivisionRow row, Timetable? schedule, LectureSlotConfig? config)
        {
            var configuredDays = config?.SlotGroups.SelectMany(group => group.ActiveDays).ToHashSet() ?? [];
            var slots = schedule?.Slots.Where(slot => slot.Day == weekday).ToList() ?? [];
            var day = EffectiveTimetableDay.Resolve(exceptions.Where(exception => exception.AppliesToAll ||
                exception.StandardId == row.StandardId && (!exception.DivisionId.HasValue || exception.DivisionId == row.DivisionId)).ToList(),
                configuredDays.Count == 0 ? slots.Count > 0 : configuredDays.Contains((int)weekday));
            var periods = new List<DailyTimetablePeriodDto>();
            if (schedule != null && day.IsWorkingDay)
            {
                foreach (var slot in slots.Where(slot => day.Contains(slot.StartTime, slot.EndTime)))
                {
                    if (slot.SlotType == SlotType.Break)
                        periods.Add(NewPeriod(slot));
                    else
                        periods.AddRange(slot.Subjects.Select(subject => TeachingPeriod(schedule, slot, subject)));
                }

                foreach (var slot in config?.GetBreaksForDay((int)weekday) ?? [])
                {
                    if (day.Contains(slot.StartTime, slot.EndTime) &&
                        !periods.Any(period => period.Start.TimeOfDay == slot.StartTime.ToTimeSpan() && period.End.TimeOfDay == slot.EndTime.ToTimeSpan()))
                        periods.Add(new(slot.Id, null, null, At(slot.StartTime), At(slot.EndTime), "break"));
                }
            }

            return new(row.StandardId, row.StandardName, row.DivisionId, row.DivisionName, schedule?.Id,
                day.Type == "holiday" ? day.Type : schedule == null ? "noPublishedTimetable" : day.Type ?? "workingDay",
                day.Title, periods.OrderBy(period => period.Start).ThenBy(period => period.PeriodNumber)
                    .ThenBy(period => period.SlotSubjectId).ToList());
        }

        DateTimeOffset At(TimeOnly time) => EffectiveTimetableDay.At(input.Date, time);
        DailyTimetablePeriodDto NewPeriod(TimetableSlot slot) =>
            new(slot.Id, null, slot.Sequence, At(slot.StartTime), At(slot.EndTime), "break");

        DailyTimetablePeriodDto TeachingPeriod(Timetable schedule, TimetableSlot slot, TimetableSlotSubject subject)
        {
            var staffMember = subject.TeacherId is Guid teacherId ? ResolveEmployee(employeeRefs, teacherId) : null;
            var changes = duties[(schedule.Id, schedule.StandardId, schedule.DivisionId, subject.Id)]
                .Where(duty => EffectiveTimetableDay.IsForAssignment(duty, slot, subject) &&
                    MatchesOriginalTeacher(duty.OriginalTeacherId, subject.TeacherId, staffMember) &&
                    duty.StartTime < slot.EndTime && duty.EndTime > slot.StartTime).OrderBy(duty => duty.StartTime)
                .ThenBy(duty => duty.Id).ToList();
            var confirmed = EffectiveTimetableDay.ConfirmedFullPeriod(changes, slot);
            var pending = changes.FirstOrDefault(duty => duty.Status is SubstitutionStatus.WaitingAck or SubstitutionStatus.Assigned &&
                duty.AcknowledgementRequired && duty.ConflictStatus != SubstitutionConflictStatus.HardBlock);
            var partial = changes.FirstOrDefault(EffectiveTimetableDay.IsConfirmed);
            var originalId = staffMember?.Id ?? subject.TeacherId;
            var absent = subject.TeacherId is Guid reference && unavailable[reference].Any(window =>
                window.FullDay || window.Start < slot.EndTime && window.End > slot.StartTime);
            var status = confirmed != null ? "substituted" : partial != null ? "partialCover" :
                pending != null ? "awaitingAcknowledgement" : absent || originalId == null ? "uncovered" : "scheduled";
            return new(slot.Id, subject.Id, slot.Sequence, At(slot.StartTime), At(slot.EndTime), "period")
            {
                SubjectId = subject.SubjectId, SubjectName = subjectNames.GetValueOrDefault(subject.SubjectId),
                ElectiveGroupId = slot.ElectiveGroupId, OriginalTeacherId = originalId, OriginalTeacherName = staffMember?.EmployeeName,
                EffectiveTeacherId = confirmed?.SubstituteTeacherId ?? (absent ? null : originalId),
                EffectiveTeacherName = confirmed == null ? (absent ? null : staffMember?.EmployeeName) : confirmed.SubstituteTeacherName,
                RoomId = confirmed?.AssignedRoomId ?? subject.RoomId,
                RoomName = confirmed?.AssignedRoomId != null ? confirmed.AssignedRoomName :
                    subject.RoomId is Guid roomId ? roomNames?.GetValueOrDefault(roomId) : null,
                CoverageStatus = status, SubstitutionId = (confirmed ?? partial ?? pending ?? changes.FirstOrDefault())?.Id,
                Cover = changes.Select(duty => new DailyTimetableCoverDto(duty.Id, At(duty.StartTime), At(duty.EndTime),
                    EffectiveTimetableDay.IsConfirmed(duty) ? "confirmed" : duty.Status.ToString())
                    { SubstituteTeacherId = duty.SubstituteTeacherId }).ToList()
            };
        }
    }

    private static bool MatchesOriginalTeacher(Guid? dutyTeacherId, Guid? scheduledTeacherId, Employee? employee) =>
        !dutyTeacherId.HasValue || dutyTeacherId == scheduledTeacherId || dutyTeacherId == employee?.Id ||
        dutyTeacherId == employee?.UserId;

    private static Employee? ResolveEmployee(ILookup<Guid, Employee> references, Guid id)
    {
        var matches = references[id].DistinctBy(employee => employee.Id).ToList();
        return matches.Find(employee => employee.Id == id) ?? (matches.Count == 1 ? matches[0] : null);
    }

    private async Task<IQueryable<Timetable>> MatchDivisionsAsync(IQueryable<Timetable> query, Guid tenantId, Guid[] divisionIds)
    {
        var matchingDivisions = (await divisions.GetQueryableAsync()).Where(division =>
            division.TenantId == tenantId && Enumerable.Contains(divisionIds, division.Id));
        return query.Where(timetable => timetable.TenantId == tenantId && timetable.Status == TimetableStatus.Published &&
            matchingDivisions.Any(division => division.Id == timetable.DivisionId && division.StandardId == timetable.StandardId));
    }

    private async Task<ILookup<Guid, UnavailableWindow>> ReadUnavailableAsync(DailyTimetableInput input, Guid tenantId,
        DateTime date, Guid[] teacherIds, IReadOnlyCollection<Employee> staff)
    {
        var references = teacherIds.Concat(staff.Select(employee => employee.Id))
            .Concat(staff.Where(employee => employee.UserId.HasValue).Select(employee => employee.UserId!.Value))
            .Distinct().ToArray();
        var records = await availability.GetListAsync(record => record.TenantId == tenantId && record.AvailabilityDate == date &&
            !record.IsCancelled && (!record.AcademicYearId.HasValue || record.AcademicYearId == input.AcademicYearId) &&
            record.TeacherId.HasValue && Enumerable.Contains(references, record.TeacherId.Value));
        var staffByReference = staff.SelectMany(employee => new Guid?[] { employee.Id, employee.UserId }
            .Where(id => id.HasValue).Select(id => (Id: id!.Value, Employee: employee))).ToLookup(item => item.Id, item => item.Employee);
        var shifts = records.Any(record => record.SourceType == TeacherAvailabilitySource.Attendance && record.AttendanceWindowBasis == null)
            ? await attendanceWindows.LoadShiftsAsync(staff, input.Date, input.Date) : [];
        var shiftsByEmployee = shifts.ToLookup(shift => shift.EmployeeId);
        return records.SelectMany(record =>
        {
            var teacherId = record.TeacherId!.Value;
            var employee = ResolveEmployee(staffByReference, teacherId);
            var shift = record.SourceType == TeacherAvailabilitySource.Attendance && employee != null
                ? shiftsByEmployee[employee.Id].SingleOrDefault(item => item.Covers(input.Date)) : null;
            var refs = new Guid?[] { teacherId, employee?.Id, employee?.UserId }.OfType<Guid>().Distinct();
            if (AttendanceAvailabilityWindowResolver.UsesRecordedWindow(record))
            {
                return AttendanceAvailabilityWindowResolver.GetRecordedWindow(record) is { } recorded
                    ? refs.Select(reference => new UnavailableWindow(reference, recorded.Start, recorded.End, false))
                    : [];
            }

            var snapshot = shift == null ? null : EmployeeShiftResolver.Snapshot(shift);
            var (start, end) = AttendanceAvailabilityWindowResolver.Resolve(snapshot, record.IsFullDay, record.StartTime, record.EndTime);
            var fullDay = record.IsFullDay && (snapshot == null || snapshot.EndTime <= snapshot.StartTime);
            return refs.Select(reference => new UnavailableWindow(reference, start, end, fullDay));
        }).ToLookup(window => window.TeacherId);
    }

    private sealed record DivisionRow(Guid StandardId, string StandardName, Guid DivisionId, string DivisionName, Guid StageId);
    private sealed record UnavailableWindow(Guid TeacherId, TimeOnly Start, TimeOnly End, bool FullDay);
}
