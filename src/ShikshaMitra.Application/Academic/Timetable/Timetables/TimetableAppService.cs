using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Academic.Timetable.Settings.LectureSlots;
using ShikshaMitra.Academic.Timetable.Settings.WeeklyLectureSlots;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Timetable.Timetables;

[RemoteService(IsEnabled = false)]
[Authorize]
public partial class TimetableAppService(
    ITimetableRepository timetableRepository,
    TimetableManager timetableManager,
    ILectureSlotConfigRepository lectureSlotConfigRepository,
    IWeeklyLectureSlotRepository weeklyLectureSlotRepository,
    IRepository<Standard, Guid> standardRepository,
    IRepository<Division, Guid> divisionRepository,
    IRepository<Subject, Guid> subjectRepository,
    IRepository<ElectiveGroup, Guid> electiveGroupRepository,
    IRepository<Room, Guid> roomRepository,
    IRepository<AssignedSubject, Guid> assignedSubjectRepository,
    IRepository<Student, Guid> studentRepository,
    IRepository<StudentElectiveSelection, Guid> studentElectiveSelectionRepository,
    TimetableReportPdfService timetableReportPdfService,
    ITenantRepository tenantRepository,
    IRepository<Employee, Guid> employeeRepository,
    IUserScopeAccessService userScopeAccessService,
    SchoolIdentityDocumentService schoolIdentity,
    TimetableNotificationDelivery notificationDelivery
) : ApplicationService, ITimetableAppService
{
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View)]
    public async Task<TimetableResponseDto> GetByStandardAndDivisionAsync(Guid standardId, Guid divisionId, bool includeDraft = false)
    {
        await EnsureCurrentUserCanAccessAsync(standardId, divisionId, "timetable-read");
        var timetable = await timetableRepository.FindByStandardAndDivisionAsync(standardId, divisionId);
        if (includeDraft && timetable?.GetDraftRevision() is { } draftJson)
        {
            var draft = JsonSerializer.Deserialize<SaveTimetableDto>(draftJson)
                ?? throw new BusinessException("Academic:Timetable:InvalidDraftRevision");
            var draftTimetable = new Timetable(timetable.Id, timetable.TenantId, standardId, divisionId);
            ReplaceSlotsFromInput(draftTimetable, draft);
            timetable = draftTimetable;
        }
        var slotConfig = await lectureSlotConfigRepository.FindByStandardIdAsync(standardId);

        var savedSlotsByDay = timetable?.Slots
            .GroupBy(s => s.Day)
            .ToDictionary(g => g.Key, g => g.ToList())
            ?? new Dictionary<TimetableDayOfWeek, List<TimetableSlot>>();

        var hasSavedData = savedSlotsByDay.Any(kv => kv.Value.Count > 0);

        // Weekly lecture slot is needed for totalSlots in subject summary
        var weeklySlot = await weeklyLectureSlotRepository.FindByStandardIdAsync(standardId);

        var allAssignedSubjects = await assignedSubjectRepository.GetListAsync(a => a.StandardId == standardId);
        var assignedSubjects = allAssignedSubjects.Where(a => a.Status == SubjectStatus.Published).ToList();
        var publishedWeeklySubjects = TimetableWeeklyLectureRequirements.Effective(weeklySlot?.Subjects ?? [], assignedSubjects);
        // Saved slots still need their allocation reference while an allocation is being revised as Draft.
        var assignedSubjectBySubjectId = allAssignedSubjects
            .GroupBy(a => a.SubjectId)
            .ToDictionary(g => g.Key, g => g.First().Id);
        var selectedElectiveSubjectIdsByGroup = await GetSelectedElectiveSubjectIdsByGroupAsync(standardId, divisionId);
        var savedSubjects = timetable?.Slots.SelectMany(slot => slot.Subjects).ToList() ?? [];
        var savedElectiveGroupIds = timetable?.Slots
            .Where(slot => slot.ElectiveGroupId.HasValue)
            .Select(slot => slot.ElectiveGroupId!.Value)
            .Distinct().ToArray() ?? [];
        // Division selections can synthesize an unsaved subject with no allocation.
        // Retain raw saved references too, including allocations being revised as Draft.
        var subjectIds = savedSubjects.Select(subject => subject.SubjectId)
            .Concat(assignedSubjects.Select(assignment => assignment.SubjectId))
            .Concat(selectedElectiveSubjectIdsByGroup
                .Where(selection => Enumerable.Contains(savedElectiveGroupIds, selection.Key))
                .SelectMany(selection => selection.Value))
            .Distinct().ToArray();
        var electiveGroupIds = savedElectiveGroupIds
            .Concat(assignedSubjects.Where(assignment => assignment.ElectiveGroupId.HasValue)
                .Select(assignment => assignment.ElectiveGroupId!.Value))
            .Distinct().ToArray();
        var roomIds = savedSubjects.Where(subject => subject.RoomId.HasValue)
            .Select(subject => subject.RoomId!.Value).Distinct().ToArray();

        var subjects = subjectIds.Length > 0
            ? await subjectRepository.GetListAsync(subject => Enumerable.Contains(subjectIds, subject.Id)) : [];
        var electiveGroups = electiveGroupIds.Length > 0
            ? await electiveGroupRepository.GetListAsync(group => Enumerable.Contains(electiveGroupIds, group.Id)) : [];
        var rooms = roomIds.Length > 0
            ? await roomRepository.GetListAsync(room => Enumerable.Contains(roomIds, room.Id)) : [];

        var teacherIds = hasSavedData
            ? timetable!.Slots.SelectMany(s => s.Subjects).Select(sub => sub.TeacherId).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList()
            : new List<Guid>();
        var employees = teacherIds.Count > 0
            ? await employeeRepository.GetListAsync(e => teacherIds.Contains(e.Id))
            : new List<Employee>();

        // Compute occupied slots per subject across all days in this timetable
        var occupiedBySubject = hasSavedData
            ? timetable!.Slots.SelectMany(s => s.Subjects).GroupBy(ss => ss.SubjectId)
                .ToDictionary(g => g.Key, g => g.Count())
            : new Dictionary<Guid, int>();
        var occupiedByElective = hasSavedData
            ? timetable!.Slots
                .Where(s => s.ElectiveGroupId.HasValue)
                .GroupBy(s => s.ElectiveGroupId!.Value)
                .ToDictionary(g => g.Key, g => g.Count())
            : new Dictionary<Guid, int>();

        // For slot-level subject TotalSlots/OccupiedSlots display (existing per-slot logic)
        var totalSlotsBySubject = publishedWeeklySubjects
            .Where(s => s.SubjectId.HasValue)
            .ToDictionary(s => s.SubjectId!.Value, s => s.WeeklyLectures);
        var totalSlotsByElective = publishedWeeklySubjects
            .Where(s => s.ElectiveGroupId.HasValue)
            .ToDictionary(s => s.ElectiveGroupId!.Value, s => s.WeeklyLectures);

        // Build a (day, startTime, endTime) → (SlotType, BreakType) lookup from the slot config.
        // Must be keyed per-day: different day groups can share the same time slot with different
        // types (e.g. Mon-Fri has 09:00-09:30 as BREAK, Saturday has 08:00-08:30 as BREAK).
        // A flat (startTime, endTime) key causes Saturday's break to override Mon-Fri's lecture
        // at the same time slot whenever the groups happen to be iterated in the wrong order.
        var slotTypeByDayAndTime = new Dictionary<(TimetableDayOfWeek, TimeOnly, TimeOnly), (SlotType, BreakType?)>();
        if (slotConfig != null)
        {
            foreach (var group in slotConfig.SlotGroups)
            {
                foreach (var dayIdx in group.ActiveDays)
                {
                    var groupDay = (TimetableDayOfWeek) dayIdx;
                    foreach (var ts in group.TimeSlots)
                        slotTypeByDayAndTime.TryAdd((groupDay, ts.StartTime, ts.EndTime), (ts.SlotType, ts.BreakType));
                }
            }
        }

        var response = new TimetableResponseDto();

        // Always return all 6 days. Days with saved data use saved data;
        // days without saved data use slot config time slots as placeholders (empty subjects).
        foreach (var day in Enum.GetValues<TimetableDayOfWeek>())
        {
            var dayName = day.ToString().ToUpperInvariant();
            var dayIndex = (int)day;

            var slotGroup = slotConfig?.SlotGroups
                .FirstOrDefault(g => g.AppliesToDay(dayIndex));
            var configTimeSlots = slotGroup?.TimeSlots.OrderBy(ts => ts.StartTime).ToList();

            if (configTimeSlots != null && configTimeSlots.Count > 0)
            {
                response.Days[dayName] = configTimeSlots.Select((ts, index) =>
                {
                    var matchingSavedSlot = savedSlotsByDay.TryGetValue(day, out var savedSlots)
                        ? savedSlots.FirstOrDefault(s => s.StartTime == ts.StartTime && s.EndTime == ts.EndTime)
                        : null;

                    if (matchingSavedSlot != null)
                    {
                        var resolvedSubjects = BuildSlotSubjectResponses(
                            matchingSavedSlot,
                            subjects,
                            rooms,
                            employees,
                            assignedSubjectBySubjectId,
                            totalSlotsBySubject,
                            totalSlotsByElective,
                            occupiedBySubject,
                            occupiedByElective,
                            selectedElectiveSubjectIdsByGroup);

                        return new TimetableSlotResponseDto
                        {
                            Sequence = index + 1,
                            StartTime = ts.StartTime.ToString("HH:mm"),
                            EndTime = ts.EndTime.ToString("HH:mm"),
                            Type = ts.SlotType,
                            BreakType = ts.BreakType,
                            SubjectType = matchingSavedSlot.SubjectType,
                            ElectiveGroupId = matchingSavedSlot.ElectiveGroupId,
                            ElectiveGroupName = matchingSavedSlot.ElectiveGroupId.HasValue
                                ? (resolvedSubjects.Count == 1 ? resolvedSubjects[0].Name : electiveGroups.FirstOrDefault(eg => eg.Id == matchingSavedSlot.ElectiveGroupId.Value)?.Name)
                                : null,
                            ElectiveGroupColor = matchingSavedSlot.ElectiveGroupId.HasValue
                                ? electiveGroups.FirstOrDefault(eg => eg.Id == matchingSavedSlot.ElectiveGroupId.Value)?.Color
                                : null,
                            Subjects = resolvedSubjects
                        };
                    }
                    else
                    {
                        return new TimetableSlotResponseDto
                        {
                            Sequence = index + 1,
                            StartTime = ts.StartTime.ToString("HH:mm"),
                            EndTime = ts.EndTime.ToString("HH:mm"),
                            Type = ts.SlotType,
                            BreakType = ts.BreakType,
                            SubjectType = null,
                            ElectiveGroupId = null,
                            ElectiveGroupName = null,
                            Subjects = []
                        };
                    }
                }).ToList();
            }
            else if (savedSlotsByDay.TryGetValue(day, out var savedSlots) && savedSlots.Count > 0)
            {
                response.Days[dayName] = savedSlots.OrderBy(s => s.Sequence).Select(slot =>
                {
                    var (resolvedType, resolvedBreakType) = slotTypeByDayAndTime.TryGetValue(
                        (slot.Day, slot.StartTime, slot.EndTime), out var configType)
                        ? configType
                        : (slot.SlotType, slot.BreakType);
                    var resolvedSubjects = BuildSlotSubjectResponses(
                        slot,
                        subjects,
                        rooms,
                        employees,
                        assignedSubjectBySubjectId,
                        totalSlotsBySubject,
                        totalSlotsByElective,
                        occupiedBySubject,
                        occupiedByElective,
                        selectedElectiveSubjectIdsByGroup);

                    return new TimetableSlotResponseDto
                    {
                        Sequence = slot.Sequence,
                        StartTime = slot.StartTime.ToString("HH:mm"),
                        EndTime = slot.EndTime.ToString("HH:mm"),
                        Type = resolvedType,
                        BreakType = resolvedBreakType,
                        SubjectType = slot.SubjectType,
                        ElectiveGroupId = slot.ElectiveGroupId,
                        ElectiveGroupName = slot.ElectiveGroupId.HasValue
                        ? (resolvedSubjects.Count == 1 ? resolvedSubjects[0].Name : electiveGroups.FirstOrDefault(eg => eg.Id == slot.ElectiveGroupId.Value)?.Name)
                        : null,
                        ElectiveGroupColor = slot.ElectiveGroupId.HasValue
                        ? electiveGroups.FirstOrDefault(eg => eg.Id == slot.ElectiveGroupId.Value)?.Color
                        : null,
                        Subjects = resolvedSubjects
                    };
                }).ToList();
            }
            else
            {
                response.Days[dayName] = [];
            }
        }

        // Compute overall slot summary across all days
        var totalSlots = response.Days.Values.Sum(slots => slots.Count);
        var occupiedSlots = response.Days.Values.Sum(slots => slots.Count(s => s.Subjects.Count > 0));
        response.TotalSlots = totalSlots;
        response.OccupiedSlots = occupiedSlots;
        response.UnoccupiedSlots = totalSlots - occupiedSlots;

        // Build subject summary from assigned subjects (always populated, even if no weekly slot plan).
        // totalSlots comes from weeklySlot when configured; otherwise 0.
        // occupiedSlots = 0 when no timetable saved yet → unoccupiedSlots = totalSlots.
        if (assignedSubjects.Count > 0)
        {
            var coreOccupied = timetable?.Slots
                .Where(s => s.ElectiveGroupId == null)
                .SelectMany(s => s.Subjects)
                .GroupBy(ss => ss.SubjectId)
                .ToDictionary(g => g.Key, g => g.Count())
                ?? new Dictionary<Guid, int>();

            var electiveOccupied = timetable?.Slots
                .Where(s => s.ElectiveGroupId.HasValue)
                .GroupBy(s => s.ElectiveGroupId!.Value)
                .ToDictionary(g => g.Key, g => g.Count())
                ?? new Dictionary<Guid, int>();

            // Core subjects: one entry per distinct subjectId with no electiveGroupId
            var coreEntries = assignedSubjects
                .Where(a => a.ElectiveGroupId == null)
                .GroupBy(a => a.SubjectId)
                .Select(g =>
                {
                    var assigned = g.First();
                    var subject = subjects.FirstOrDefault(s => s.Id == assigned.SubjectId);
                    var weeklyEntry = publishedWeeklySubjects.FirstOrDefault(w => w.SubjectId == assigned.SubjectId);
                    var total = weeklyEntry?.WeeklyLectures ?? 0;
                    var occupied = coreOccupied.GetValueOrDefault(assigned.SubjectId, 0);
                    return new TimetableSubjectSummaryDto
                    {
                        Id = weeklyEntry?.Id ?? assigned.Id,
                        SubjectAssignmentId = assigned.Id,
                        SubjectType = SubjectType.Core,
                        ElectiveGroupId = null,
                        ElectiveGroupName = null,
                        Color = subject?.Color,
                        TotalSlots = total,
                        OccupiedSlots = occupied,
                        UnoccupiedSlots = total - occupied,
                        Subjects =
                        [
                            new TimetableSummarySubjectDto
                            {
                                SubjectAssignmentId = assigned.Id,
                                SubjectType = SubjectType.Core,
                                SubjectId = assigned.SubjectId,
                                SubjectName = subject?.Name ?? string.Empty,
                                SubjectCode = assigned.SubjectCode,
                                Color = subject?.Color
                            }
                        ]
                    };
                }).ToList();

            // Elective subjects: one entry per distinct electiveGroupId.
            // When student elective selections exist for this division, filter to only the
            // subjects that students actually selected — so the timetable palette and grid
            // show "Pt" instead of "Computer | Pt" when 100% of students chose Pt.
            var electiveEntries = assignedSubjects
                .Where(a => a.ElectiveGroupId.HasValue)
                .GroupBy(a => a.ElectiveGroupId!.Value)
                .Select(g =>
                {
                    var groupId = g.Key;
                    var group = electiveGroups.FirstOrDefault(eg => eg.Id == groupId);
                    var weeklyEntry = publishedWeeklySubjects.FirstOrDefault(w => w.ElectiveGroupId == groupId);
                    var total = weeklyEntry?.WeeklyLectures ?? 0;
                    var occupied = electiveOccupied.GetValueOrDefault(groupId, 0);

                    // Use per-division student selections when available; fall back to all assigned subjects.
                    var selectedForGroup = selectedElectiveSubjectIdsByGroup
                        .GetValueOrDefault(groupId, g.Select(a => a.SubjectId).ToList());

                    var groupSubjects = g
                        .Where(a => selectedForGroup.Contains(a.SubjectId))
                        .Select(a =>
                        {
                            var subject = subjects.FirstOrDefault(s => s.Id == a.SubjectId);
                            return new TimetableSummarySubjectDto
                            {
                                SubjectAssignmentId = a.Id,
                                SubjectType = SubjectType.Elective,
                                SubjectId = a.SubjectId,
                                SubjectName = subject?.Name ?? string.Empty,
                                SubjectCode = a.SubjectCode,
                                Color = subject?.Color
                            };
                        }).ToList();

                    // When only one subject remains after filtering, use its name as the
                    // display name so the palette shows "Pt" instead of the group name.
                    var displayName = groupSubjects.Count == 1
                        ? groupSubjects[0].SubjectName
                        : group?.Name;

                    return new TimetableSubjectSummaryDto
                    {
                        Id = weeklyEntry?.Id ?? groupId,
                        SubjectAssignmentId = g.First().Id,
                        SubjectType = SubjectType.Elective,
                        ElectiveGroupId = groupId,
                        ElectiveGroupName = displayName,
                        Color = group?.Color,
                        TotalSlots = total,
                        OccupiedSlots = occupied,
                        UnoccupiedSlots = total - occupied,
                        Subjects = groupSubjects
                    };
                }).ToList();

            response.SubjectSummary = [.. coreEntries, .. electiveEntries];
        }

        return response;
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View)]
    public async Task<EmployeeTimetableResponseDto> GetByEmployeeAsync(Guid employeeId, Guid? academicYearId = null)
    {
        var employee = await employeeRepository.FindAsync(employeeId);
        var teacherReferenceIds = new HashSet<Guid> { employeeId };
        if (employee?.UserId is { } userId)
        {
            teacherReferenceIds.Add(userId);
        }

        var timetables = new List<Timetable>();
        foreach (var teacherReferenceId in teacherReferenceIds)
        {
            timetables.AddRange(await timetableRepository.GetByEmployeeIdAsync(teacherReferenceId, academicYearId));
        }
        timetables = timetables.DistinctBy(timetable => timetable.Id).ToList();
        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        timetables = timetables.FilterByUserScope(scope).ToList();

        var standardIds = timetables.Select(t => t.StandardId).Distinct().ToList();
        var divisionIds = timetables.Select(t => t.DivisionId).Distinct().ToList();
        var subjectIds = timetables
            .SelectMany(t => t.Slots)
            .SelectMany(s => s.Subjects)
            .Where(s => s.TeacherId.HasValue && teacherReferenceIds.Contains(s.TeacherId.Value))
            .Select(s => s.SubjectId)
            .Distinct()
            .ToList();
        var roomIds = timetables
            .SelectMany(t => t.Slots)
            .SelectMany(s => s.Subjects)
            .Where(s => s.TeacherId.HasValue && teacherReferenceIds.Contains(s.TeacherId.Value) && s.RoomId.HasValue)
            .Select(s => s.RoomId!.Value)
            .Distinct()
            .ToList();
        var electiveGroupIds = timetables
            .SelectMany(t => t.Slots)
            .Where(s => s.ElectiveGroupId.HasValue && s.Subjects.Any(subject => subject.TeacherId.HasValue && teacherReferenceIds.Contains(subject.TeacherId.Value)))
            .Select(s => s.ElectiveGroupId!.Value)
            .Distinct()
            .ToList();

        var standards = standardIds.Count > 0
            ? await standardRepository.GetListAsync(s => standardIds.Contains(s.Id))
            : [];
        var divisions = divisionIds.Count > 0
            ? await divisionRepository.GetListAsync(d => divisionIds.Contains(d.Id))
            : [];
        var subjects = subjectIds.Count > 0
            ? await subjectRepository.GetListAsync(s => subjectIds.Contains(s.Id))
            : [];
        var rooms = roomIds.Count > 0
            ? await roomRepository.GetListAsync(r => roomIds.Contains(r.Id))
            : [];
        var electiveGroups = electiveGroupIds.Count > 0
            ? await electiveGroupRepository.GetListAsync(g => electiveGroupIds.Contains(g.Id))
            : [];
        var assignedSubjects = subjectIds.Count > 0 && standardIds.Count > 0
            ? await assignedSubjectRepository.GetListAsync(a =>
                standardIds.Contains(a.StandardId) &&
                subjectIds.Contains(a.SubjectId) &&
                a.Status == SubjectStatus.Published)
            : [];

        var response = new EmployeeTimetableResponseDto
        {
            EmployeeId = employeeId,
            EmployeeName = employee?.EmployeeName,
            AcademicYearId = academicYearId
        };

        foreach (var day in Enum.GetValues<TimetableDayOfWeek>())
        {
            var dayName = day.ToString().ToUpperInvariant();
            response.Days[dayName] = [];
        }

        foreach (var timetable in timetables)
        {
            var standard = standards.FirstOrDefault(s => s.Id == timetable.StandardId);
            var division = divisions.FirstOrDefault(d => d.Id == timetable.DivisionId);

            foreach (var slot in timetable.Slots
                .Where(s => s.Subjects.Any(subject => subject.TeacherId.HasValue && teacherReferenceIds.Contains(subject.TeacherId.Value)))
                .OrderBy(s => s.Day)
                .ThenBy(s => s.Sequence)
                .ThenBy(s => s.StartTime))
            {
                var dayName = slot.Day.ToString().ToUpperInvariant();
                var electiveGroup = slot.ElectiveGroupId.HasValue
                    ? electiveGroups.FirstOrDefault(g => g.Id == slot.ElectiveGroupId.Value)
                    : null;

                foreach (var slotSubject in slot.Subjects.Where(s => s.TeacherId.HasValue && teacherReferenceIds.Contains(s.TeacherId.Value)))
                {
                    var subject = subjects.FirstOrDefault(s => s.Id == slotSubject.SubjectId);
                    var room = slotSubject.RoomId.HasValue
                        ? rooms.FirstOrDefault(r => r.Id == slotSubject.RoomId.Value)
                        : null;
                    var assignedSubject = assignedSubjects.FirstOrDefault(a =>
                        a.StandardId == timetable.StandardId &&
                        a.SubjectId == slotSubject.SubjectId);

                    response.Days[dayName].Add(new EmployeeTimetableSlotResponseDto
                    {
                        TimetableId = timetable.Id,
                        TimetableSlotId = slot.Id,
                        StandardId = timetable.StandardId,
                        StandardName = standard?.Name ?? string.Empty,
                        DivisionId = timetable.DivisionId,
                        DivisionName = division?.Name ?? string.Empty,
                        Sequence = slot.Sequence,
                        StartTime = slot.StartTime.ToString("HH:mm"),
                        EndTime = slot.EndTime.ToString("HH:mm"),
                        Type = slot.SlotType,
                        BreakType = slot.BreakType,
                        SubjectType = slot.SubjectType,
                        ElectiveGroupId = slot.ElectiveGroupId,
                        ElectiveGroupName = electiveGroup?.Name,
                        ElectiveGroupColor = electiveGroup?.Color,
                        SubjectAssignmentId = assignedSubject?.Id ?? Guid.Empty,
                        SubjectId = slotSubject.SubjectId,
                        SubjectName = subject?.Name ?? string.Empty,
                        SubjectCode = assignedSubject?.SubjectCode,
                        SubjectColor = subject?.Color,
                        RoomId = slotSubject.RoomId,
                        RoomName = room?.RoomName
                    });
                }
            }
        }

        foreach (var daySlots in response.Days.Values)
        {
            daySlots.Sort((left, right) =>
            {
                var timeCompare = string.Compare(left.StartTime, right.StartTime, StringComparison.Ordinal);
                if (timeCompare != 0)
                {
                    return timeCompare;
                }

                var sequenceCompare = left.Sequence.CompareTo(right.Sequence);
                if (sequenceCompare != 0)
                {
                    return sequenceCompare;
                }

                return string.Compare(left.StandardName, right.StandardName, StringComparison.Ordinal);
            });
        }

        response.TotalSlots = response.Days.Values.Sum(slots => slots.Count);
        return response;
    }
}
