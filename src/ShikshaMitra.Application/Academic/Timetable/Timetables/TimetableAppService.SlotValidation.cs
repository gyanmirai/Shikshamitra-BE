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

public partial class TimetableAppService
{
    private static void EnsureTimetableEditable(Timetable timetable)
    {
        if (timetable.Status == TimetableStatus.Published)
        {
            throw new BusinessException("Academic:Timetable:PublishedTimetableLocked")
                .WithData("StandardId", timetable.StandardId)
                .WithData("DivisionId", timetable.DivisionId)
                .WithData("message", "Published timetable cannot be edited directly. Create a new draft/change workflow before changing slots, teachers, or rooms.");
        }
    }

    private async Task EnsureTimetableReadyToPublishAsync(Timetable timetable)
    {
        var lectureSlotConfig = await lectureSlotConfigRepository.FindByStandardIdAsync(timetable.StandardId);
        if (lectureSlotConfig == null || lectureSlotConfig.SlotGroups.Count == 0)
        {
            throw new BusinessException(TimetableErrorCodes.LectureSlotConfigNotFound)
                .WithData("StandardId", timetable.StandardId);
        }

        var weeklySlot = await weeklyLectureSlotRepository.FindByStandardIdAsync(timetable.StandardId);
        if (weeklySlot == null || weeklySlot.Subjects.Count == 0)
        {
            throw new BusinessException(TimetableErrorCodes.WeeklyLectureSlotNotFound)
                .WithData("StandardId", timetable.StandardId);
        }
        var publishedAssignments = await assignedSubjectRepository.GetListAsync(a =>
            a.StandardId == timetable.StandardId &&
            a.Status == SubjectStatus.Published);
        var publishedWeeklySubjects = TimetableWeeklyLectureRequirements.Effective(weeklySlot.Subjects, publishedAssignments);
        if (publishedWeeklySubjects.Count == 0)
        {
            throw new BusinessException(TimetableErrorCodes.WeeklyLectureSlotNotFound)
                .WithData("StandardId", timetable.StandardId);
        }

        var periodSlots = timetable.Slots
            .Where(s => s.SlotType == SlotType.Period)
            .ToList();
        if (periodSlots.Count == 0)
        {
            throw new BusinessException("Academic:Timetable:NoTeachingSlots")
                .WithData("StandardId", timetable.StandardId)
                .WithData("DivisionId", timetable.DivisionId);
        }

        EnsureNoDuplicateTimetableSlots(periodSlots);
        EnsureNoDuplicateTeacherOrRoomInsideSlot(periodSlots);
        TimetableWeeklyLectureRequirements.EnsureMatches(timetable, periodSlots, publishedWeeklySubjects);
    }

    private void ReplaceSlotsFromInput(Timetable timetable, SaveTimetableDto input)
    {
        var existingSlots = timetable.Slots.GroupBy(slot => (slot.Day, slot.Sequence))
            .ToDictionary(group => group.Key, group => group.First());
        var updatedSlots = new List<TimetableSlot>();

        foreach (var (day, slots) in input.Timetable)
        {
            foreach (var slotDto in slots)
            {
                if (existingSlots.Remove((day, slotDto.Sequence), out var slot))
                {
                    slot.UpdateSchedule(slotDto.StartTime, slotDto.EndTime, slotDto.Type,
                        slotDto.BreakType, slotDto.SubjectType, slotDto.ElectiveGroupId);
                }
                else
                {
                    slot = new TimetableSlot(GuidGenerator.Create(), timetable.Id, day, slotDto.Sequence,
                        slotDto.StartTime, slotDto.EndTime, slotDto.Type, slotDto.BreakType,
                        slotDto.SubjectType, slotDto.ElectiveGroupId);
                }

                var existingSubjects = slot.Subjects.GroupBy(subject => subject.SubjectId)
                    .ToDictionary(group => group.Key, group => group.First());
                var updatedSubjects = new List<TimetableSlotSubject>();
                foreach (var subjectDto in slotDto.Subjects)
                {
                    if (existingSubjects.Remove(subjectDto.SubjectId, out var subject))
                    {
                        subject.AssignTeacher(subjectDto.TeacherId);
                        subject.AssignRoom(subjectDto.RoomId);
                    }
                    else
                    {
                        subject = new TimetableSlotSubject(GuidGenerator.Create(), slot.Id, subjectDto.SubjectId,
                            subjectDto.TeacherId, subjectDto.RoomId);
                    }
                    updatedSubjects.Add(subject);
                }

                slot.ReplaceSubjects(updatedSubjects);
                updatedSlots.Add(slot);
            }
        }

        timetable.ReplaceSlots(updatedSlots);
    }

    private async Task EnsureNoTeacherOrRoomConflictsAsync(Timetable timetable)
    {
        var periodSlots = timetable.Slots
            .Where(s => s.SlotType == SlotType.Period)
            .ToList();

        EnsureNoDuplicateTimetableSlots(periodSlots);
        EnsureNoDuplicateTeacherOrRoomInsideSlot(periodSlots);
        await EnsureNoTeacherOrRoomConflictsAsync(timetable, periodSlots);
    }

    private static void EnsureNoDuplicateTimetableSlots(List<TimetableSlot> periodSlots)
    {
        var duplicateSlot = periodSlots
            .GroupBy(s => new { s.Day, s.StartTime, s.EndTime })
            .FirstOrDefault(g => g.Count() > 1);

        if (duplicateSlot != null)
        {
            throw new BusinessException(TimetableErrorCodes.InvalidSlotConfiguration)
                .WithData("Day", duplicateSlot.Key.Day)
                .WithData("StartTime", duplicateSlot.Key.StartTime)
                .WithData("EndTime", duplicateSlot.Key.EndTime)
                .WithData("message", "Duplicate teaching slot found in the timetable.");
        }
    }

    private static void EnsureNoDuplicateTeacherOrRoomInsideSlot(List<TimetableSlot> periodSlots)
    {
        foreach (var slot in periodSlots)
        {
            var teacherIds = slot.Subjects
                .Where(s => s.TeacherId.HasValue)
                .Select(s => s.TeacherId!.Value)
                .ToList();
            var duplicateTeacher = teacherIds.GroupBy(id => id).FirstOrDefault(g => g.Count() > 1);
            if (duplicateTeacher != null)
            {
                throw new BusinessException(TimetableErrorCodes.TeacherConflict)
                    .WithData("TeacherId", duplicateTeacher.Key)
                    .WithData("Day", slot.Day)
                    .WithData("StartTime", slot.StartTime)
                    .WithData("EndTime", slot.EndTime);
            }

            var roomIds = slot.Subjects
                .Where(s => s.RoomId.HasValue)
                .Select(s => s.RoomId!.Value)
                .ToList();
            var duplicateRoom = roomIds.GroupBy(id => id).FirstOrDefault(g => g.Count() > 1);
            if (duplicateRoom != null)
            {
                throw new BusinessException(TimetableErrorCodes.RoomConflict)
                    .WithData("RoomId", duplicateRoom.Key)
                    .WithData("Day", slot.Day)
                    .WithData("StartTime", slot.StartTime)
                    .WithData("EndTime", slot.EndTime);
            }
        }
    }

    private Task EnsureNoTeacherOrRoomConflictsAsync(Timetable timetable, List<TimetableSlot> periodSlots)
    {
        return timetableManager.CheckConflictsAsync(timetable.StandardId, timetable.DivisionId, periodSlots);
    }

    private async Task<Dictionary<Guid, List<Guid>>> GetSelectedElectiveSubjectIdsByGroupAsync(
        Guid standardId,
        Guid divisionId)
    {
        var studentIds = (await studentRepository.GetQueryableAsync()).Where(student =>
            student.StandardId == standardId &&
            student.DivisionId == divisionId).Select(student => student.Id);
        var studentCount = await AsyncExecuter.CountAsync(studentIds);
        if (studentCount == 0)
        {
            return [];
        }

        var selections = await AsyncExecuter.ToListAsync(
            (await studentElectiveSelectionRepository.GetQueryableAsync())
                .Where(selection => studentIds.Contains(selection.StudentId))
                .Select(selection => new { selection.StudentId, selection.ElectiveGroupId, selection.SelectedSubjectId }));

        return selections
            .GroupBy(selection => selection.ElectiveGroupId)
            .Where(group => group.Select(selection => selection.StudentId).Distinct().Count() == studentCount)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(selection => selection.SelectedSubjectId)
                    .Distinct()
                    .OrderBy(subjectId => subjectId)
                    .ToList());
    }

    private static List<TimetableSubjectResponseDto> BuildSlotSubjectResponses(
        TimetableSlot slot,
        IReadOnlyCollection<Subject> subjects,
        IReadOnlyCollection<Room> rooms,
        IReadOnlyCollection<Employee> employees,
        IReadOnlyDictionary<Guid, Guid> assignedSubjectBySubjectId,
        IReadOnlyDictionary<Guid, int> totalSlotsBySubject,
        IReadOnlyDictionary<Guid, int> totalSlotsByElective,
        IReadOnlyDictionary<Guid, int> occupiedBySubject,
        IReadOnlyDictionary<Guid, int> occupiedByElective,
        IReadOnlyDictionary<Guid, List<Guid>> selectedElectiveSubjectIdsByGroup)
    {
        return ResolveSlotSubjectsForDivision(slot, selectedElectiveSubjectIdsByGroup)
            .Select(sub =>
            {
                var subject = subjects.FirstOrDefault(s => s.Id == sub.SubjectId);
                var room = sub.RoomId.HasValue
                    ? rooms.FirstOrDefault(r => r.Id == sub.RoomId.Value)
                    : null;
                var totalSlots = totalSlotsBySubject.GetValueOrDefault(sub.SubjectId, 0);
                var occupiedSlots = occupiedBySubject.GetValueOrDefault(sub.SubjectId, 0);
                if (slot.ElectiveGroupId.HasValue)
                {
                    totalSlots = totalSlotsByElective.GetValueOrDefault(slot.ElectiveGroupId.Value, totalSlots);
                    occupiedSlots = occupiedByElective.GetValueOrDefault(slot.ElectiveGroupId.Value, occupiedSlots);
                }

                return new TimetableSubjectResponseDto
                {
                    SubjectAssignmentId = assignedSubjectBySubjectId.GetValueOrDefault(sub.SubjectId),
                    SubjectId = sub.SubjectId,
                    Name = subject?.Name ?? string.Empty,
                    Color = subject?.Color,
                    TeacherId = sub.TeacherId,
                    TeacherName = sub.TeacherId.HasValue
                        ? employees.FirstOrDefault(e => e.Id == sub.TeacherId.Value)?.EmployeeName
                        : null,
                    RoomId = sub.RoomId,
                    RoomName = room?.RoomName,
                    TotalSlots = totalSlots,
                    OccupiedSlots = occupiedSlots,
                    UnoccupiedSlots = totalSlots - occupiedSlots
                };
            }).ToList();
    }

    private static List<TimetableSlotSubject> ResolveSlotSubjectsForDivision(
        TimetableSlot slot,
        IReadOnlyDictionary<Guid, List<Guid>> selectedElectiveSubjectIdsByGroup)
    {
        var savedSubjects = slot.Subjects.ToList();
        if (!slot.ElectiveGroupId.HasValue ||
            !selectedElectiveSubjectIdsByGroup.TryGetValue(slot.ElectiveGroupId.Value, out var selectedSubjectIds) ||
            selectedSubjectIds.Count == 0)
        {
            return savedSubjects;
        }

        return selectedSubjectIds
            .Select(subjectId =>
                savedSubjects.FirstOrDefault(subject => subject.SubjectId == subjectId) ??
                new TimetableSlotSubject(
                    Guid.Empty,
                    slot.Id,
                    subjectId))
            .ToList();
    }
}
