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
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.Add)]
    [UnitOfWork(true)]
    public virtual async Task SaveAsync(Guid standardId, Guid divisionId, SaveTimetableDto input)
    {
        await EnsureCurrentUserCanAccessAsync(standardId, divisionId, "timetable-save");
        await LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>()
            .AcquireAsync(CurrentTenant.Id, [standardId, divisionId]);
        var timetable = await timetableRepository.FindByStandardAndDivisionAsync(standardId, divisionId);
        var isNew = timetable == null;

        if (timetable is null)
        {
            timetable = new Timetable(
                GuidGenerator.Create(),
                CurrentTenant.Id,
                standardId,
                divisionId);
        }

        if (timetable.Status == TimetableStatus.Published && input.Status != TimetableStatus.Published)
        {
            var draftTimetable = new Timetable(timetable.Id, timetable.TenantId, standardId, divisionId);
            ReplaceSlotsFromInput(draftTimetable, input);
            await EnsureNoTeacherOrRoomConflictsAsync(draftTimetable);
            timetable.SaveDraftRevision(JsonSerializer.Serialize(input));
            await timetableRepository.UpdateAsync(timetable, autoSave: true);
            return;
        }

        var previousStatus = timetable.Status;
        var previousSchedule = previousStatus == TimetableStatus.Published ? TimetableNotificationTransition.Schedule(timetable) : [];
        ReplaceSlotsFromInput(timetable, input);

        await EnsureNoTeacherOrRoomConflictsAsync(timetable);

        if (input.Status == TimetableStatus.Published)
        {
            await EnsureTimetableReadyToPublishAsync(timetable);
            timetable.Publish();
        }
        else
        {
            timetable.SaveAsDraft();
        }

        var transition = TimetableNotificationTransition.Record(timetable, previousStatus, previousSchedule);
        if (isNew)
        {
            await timetableRepository.InsertAsync(timetable, autoSave: transition != null);
        }
        else
        {
            await timetableRepository.UpdateAsync(timetable, autoSave: transition != null);
        }
        await notificationDelivery.CaptureAsync(timetable.Id, transition, CurrentUser.Id);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.Add)]
    public async Task ValidateAsync(Guid standardId, Guid divisionId, SaveTimetableDto input)
    {
        await EnsureCurrentUserCanAccessAsync(standardId, divisionId, "timetable-validate");
        var timetable = new Timetable(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            standardId,
            divisionId);

        ReplaceSlotsFromInput(timetable, input);
        await EnsureNoTeacherOrRoomConflictsAsync(timetable);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View)]
    public async Task<TimetableManagementResponseDto> GetManagementByStandardAsync(
        Guid standardId, GetTimetableManagementInput input)
    {
        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        var lectureSlotConfig = await lectureSlotConfigRepository.FindByStandardIdAsync(standardId);

        var standard = await standardRepository.GetAsync(standardId);
        var divisionQueryable = await divisionRepository.GetQueryableAsync();
        var divisions = await AsyncExecuter.ToListAsync(
            divisionQueryable.Where(d => d.StandardId == standardId).OrderBy(d => d.Name).Select(d => new { d.Id, d.Name }));

        if (!scope.IsAdmin && !scope.HasTenantWideScope())
        {
            divisions = divisions
                .Where(division => UserScopeQueryExtensions.HasAccessToEntity(
                    new Timetable(Guid.Empty, CurrentTenant.Id, standardId, division.Id), scope))
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(input.Search))
        {
            divisions = divisions
                .Where(d => d.Name.Contains(input.Search, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var totalCount = divisions.Count;
        var pagedDivisions = divisions
            .Skip(input.SkipCount)
            .Take(input.MaxResultCount)
            .ToList();

        var pageDivisionIds = pagedDivisions.Select(division => division.Id).ToArray();
        var timetables = await AsyncExecuter.ToListAsync((await timetableRepository.WithDetailsAsync())
            .Where(timetable => timetable.StandardId == standardId && Enumerable.Contains(pageDivisionIds, timetable.DivisionId)));
        var conflictCandidates = await LoadManagementConflictCandidatesAsync(timetables);
        var weeklySlot = await weeklyLectureSlotRepository.FindByStandardIdAsync(standardId);
        var assignedSubjectsQueryable = await assignedSubjectRepository.WithDetailsAsync(a => a.Teachers);
        var assignedSubjects = await AsyncExecuter.ToListAsync(
            assignedSubjectsQueryable.Where(a =>
                a.StandardId == standardId &&
                a.Status == SubjectStatus.Published));
        var publishedWeeklySubjects = TimetableWeeklyLectureRequirements.Effective(weeklySlot?.Subjects ?? [], assignedSubjects);
        var roomsCount = await roomRepository.GetCountAsync();

        int weeklySlots = 0;
        if (lectureSlotConfig != null)
        {
            foreach (var group in lectureSlotConfig.SlotGroups)
            {
                int numDays = group.ActiveDays.Count;
                int lectureSlotsInGroup = group.TimeSlots.Count(ts => ts.SlotType == SlotType.Period);
                weeklySlots += numDays * lectureSlotsInGroup;
            }
        }

        int totalRequiredWeeklyLectures = publishedWeeklySubjects.Sum(s => s.WeeklyLectures);
        int subjectsWithoutTeachersCount = 0;
        if (publishedWeeklySubjects.Count > 0)
        {
            var weeklySubjectIds = publishedWeeklySubjects
                .Where(s => s.SubjectId.HasValue && s.WeeklyLectures > 0)
                .Select(s => s.SubjectId!.Value)
                .ToHashSet();

            var electiveGroupIds = publishedWeeklySubjects
                .Where(s => s.ElectiveGroupId.HasValue && s.WeeklyLectures > 0)
                .Select(s => s.ElectiveGroupId!.Value)
                .ToHashSet();

            subjectsWithoutTeachersCount = assignedSubjects.Count(a =>
                ((a.SubjectType == SubjectType.Core && weeklySubjectIds.Contains(a.SubjectId)) ||
                 (a.SubjectType == SubjectType.Elective && a.ElectiveGroupId.HasValue && electiveGroupIds.Contains(a.ElectiveGroupId.Value))) &&
                (a.Teachers == null || a.Teachers.Count == 0));
        }
        else
        {
            subjectsWithoutTeachersCount = assignedSubjects.Count(a => a.Teachers == null || a.Teachers.Count == 0);
        }
        bool hasRooms = roomsCount > 0;

        var items = pagedDivisions.Select(division =>
        {
            var tt = timetables.FirstOrDefault(t => t.DivisionId == division.Id);

            int filledSlots = tt?.Slots.Count(s => s.SlotType == SlotType.Period && s.Subjects.Count > 0) ?? 0;
            int subjectCompletedCount = 0;
            int subjectTotalCount = publishedWeeklySubjects.Count;
            int teacherAssignedCount = tt?.Slots.Where(s => s.SlotType == SlotType.Period).SelectMany(s => s.Subjects).Count(sub => sub.TeacherId.HasValue) ?? 0;
            int teacherTotalCount = tt?.Slots.Where(s => s.SlotType == SlotType.Period).SelectMany(s => s.Subjects).Count() ?? 0;
            int roomAssignedCount = tt?.Slots.Where(s => s.SlotType == SlotType.Period).SelectMany(s => s.Subjects).Count(sub => sub.RoomId.HasValue) ?? 0;
            int roomTotalCount = tt?.Slots.Where(s => s.SlotType == SlotType.Period).SelectMany(s => s.Subjects).Count() ?? 0;
            int conflictCount = 0;

            if (tt != null && publishedWeeklySubjects.Count > 0)
            {
                var coreOccupied = tt.Slots
                    .Where(s => s.ElectiveGroupId == null)
                    .SelectMany(s => s.Subjects)
                    .GroupBy(ss => ss.SubjectId)
                    .ToDictionary(g => g.Key, g => g.Count());

                var electiveOccupied = tt.Slots
                    .Where(s => s.ElectiveGroupId.HasValue)
                    .GroupBy(s => s.ElectiveGroupId!.Value)
                    .ToDictionary(g => g.Key, g => g.Count());

                foreach (var req in publishedWeeklySubjects)
                {
                    int assigned = 0;
                    if (req.ElectiveGroupId.HasValue)
                    {
                        assigned = electiveOccupied.GetValueOrDefault(req.ElectiveGroupId.Value, 0);
                    }
                    else if (req.SubjectId.HasValue)
                    {
                        assigned = coreOccupied.GetValueOrDefault(req.SubjectId.Value, 0);
                    }

                    if (assigned == req.WeeklyLectures)
                    {
                        subjectCompletedCount++;
                    }
                }
            }

            if (tt != null)
            {
                // 1. Same-slot conflicts
                foreach (var slot in tt.Slots.Where(s => s.SlotType == SlotType.Period))
                {
                    var slotTeachers = slot.Subjects.Where(sub => sub.TeacherId.HasValue).Select(sub => sub.TeacherId!.Value).ToList();
                    if (slotTeachers.Count != slotTeachers.Distinct().Count())
                    {
                        conflictCount += (slotTeachers.Count - slotTeachers.Distinct().Count());
                    }

                    var slotRooms = slot.Subjects.Where(sub => sub.RoomId.HasValue).Select(sub => sub.RoomId!.Value).ToList();
                    if (slotRooms.Count != slotRooms.Distinct().Count())
                    {
                        conflictCount += (slotRooms.Count - slotRooms.Distinct().Count());
                    }
                }

                foreach (var slot in tt.Slots.Where(s => s.SlotType == SlotType.Period))
                {
                    var teacherIds = slot.Subjects.Where(sub => sub.TeacherId.HasValue).Select(sub => sub.TeacherId!.Value).ToList();
                    var roomIds = slot.Subjects.Where(sub => sub.RoomId.HasValue).Select(sub => sub.RoomId!.Value).ToList();

                    if (teacherIds.Count > 0 || roomIds.Count > 0)
                    {
                        var otherTimetables = conflictCandidates[(slot.Day, slot.StartTime, slot.EndTime)]
                            .Where(candidate => candidate.StandardId != tt.StandardId || candidate.DivisionId != tt.DivisionId)
                            .GroupBy(candidate => candidate.TimetableId);
                        foreach (var otherSlots in otherTimetables)
                        {
                            conflictCount += teacherIds.Intersect(otherSlots.Where(candidate => candidate.TeacherId.HasValue)
                                .Select(candidate => candidate.TeacherId!.Value)).Count();
                            conflictCount += roomIds.Intersect(otherSlots.Where(candidate => candidate.RoomId.HasValue)
                                .Select(candidate => candidate.RoomId!.Value)).Count();
                        }
                    }
                }

                // 3. Subject over-assignment conflicts
                if (publishedWeeklySubjects.Count > 0)
                {
                    var coreOccupied = tt.Slots
                        .Where(s => s.ElectiveGroupId == null)
                        .SelectMany(s => s.Subjects)
                        .GroupBy(ss => ss.SubjectId)
                        .ToDictionary(g => g.Key, g => g.Count());

                    var electiveOccupied = tt.Slots
                        .Where(s => s.ElectiveGroupId.HasValue)
                        .GroupBy(s => s.ElectiveGroupId!.Value)
                        .ToDictionary(g => g.Key, g => g.Count());

                    foreach (var req in publishedWeeklySubjects)
                    {
                        int assigned = 0;
                        if (req.ElectiveGroupId.HasValue)
                        {
                            assigned = electiveOccupied.GetValueOrDefault(req.ElectiveGroupId.Value, 0);
                        }
                        else if (req.SubjectId.HasValue)
                        {
                            assigned = coreOccupied.GetValueOrDefault(req.SubjectId.Value, 0);
                        }

                        if (assigned > req.WeeklyLectures)
                        {
                            conflictCount += (assigned - req.WeeklyLectures);
                        }
                    }
                }
            }

            var missingItems = new List<string>();
            if (lectureSlotConfig == null || weeklySlots == 0)
            {
                missingItems.Add("Lecture Slots not configured");
            }
            if (weeklySlot == null || publishedWeeklySubjects.Count == 0)
            {
                missingItems.Add("Weekly Lectures not configured");
            }
            if (assignedSubjects.Count == 0)
            {
                missingItems.Add("Subjects not assigned to standard");
            }
            if (subjectsWithoutTeachersCount > 0)
            {
                missingItems.Add($"{subjectsWithoutTeachersCount} subjects do not have teachers assigned");
            }
            if (!hasRooms)
            {
                missingItems.Add("Rooms not configured");
            }
            if (weeklySlots > 0 && totalRequiredWeeklyLectures > weeklySlots)
            {
                missingItems.Add("Available weekly slots are less than required weekly lectures (capacity mismatch)");
            }

            bool isReady = missingItems.Count == 0;
            int totalChecklistItems = 6;
            int readinessScore = (totalChecklistItems - missingItems.Count) * 100 / totalChecklistItems;
            if (readinessScore < 0) readinessScore = 0;

            return new DivisionTimetableStatusDto
            {
                DivisionId = division.Id,
                DivisionName = division.Name,
                Status = tt?.Status ?? TimetableStatus.NotCreated,
                HasDraftRevision = tt?.GetDraftRevision() != null,
                WeeklySlots = weeklySlots,
                FilledSlots = filledSlots,
                SubjectCompletedCount = subjectCompletedCount,
                SubjectTotalCount = subjectTotalCount,
                TeacherAssignedCount = teacherAssignedCount,
                TeacherTotalCount = teacherTotalCount,
                RoomAssignedCount = roomAssignedCount,
                RoomTotalCount = roomTotalCount,
                ConflictCount = conflictCount,
                IsReady = isReady,
                ReadinessScore = readinessScore,
                MissingItems = missingItems
            };
        }).ToList();

        return new TimetableManagementResponseDto
        {
            StandardId = standardId,
            StandardName = standard.Name,
            Items = items,
            TotalCount = totalCount,
            TotalPages = (int) Math.Ceiling(totalCount / (double) input.MaxResultCount),
            CurrentPage = input.SkipCount / input.MaxResultCount + 1,
            PageSize = input.MaxResultCount
        };
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.Add)]
    public async Task AssignTeachersAsync(AssignTeachersDto input)
    {
        await EnsureCurrentUserCanAccessAsync(input.StandardId, input.DivisionId, "timetable-assign-teachers");
        var day = Enum.Parse<TimetableDayOfWeek>(input.Day, ignoreCase: true);
        var startTime = input.StartTime;
        var endTime = input.EndTime;

        var teacherIds = input.Subjects
            .Where(s => s.TeacherId.HasValue)
            .Select(s => s.TeacherId!.Value)
            .ToList();
        if (teacherIds.Count > 0)
        {
            await timetableManager.CheckTeacherConflictAsync(
                input.StandardId, input.DivisionId, day, startTime, endTime, teacherIds);
        }

        var timetable = await timetableRepository.FindByStandardAndDivisionAsync(
            input.StandardId, input.DivisionId)
            ?? throw new BusinessException(TimetableErrorCodes.TimetableNotFound);
        EnsureTimetableEditable(timetable);

        var slot = timetable.FindSlot(day, startTime, endTime)
            ?? throw new BusinessException(TimetableErrorCodes.TimetableSlotNotFound);

        foreach (var assignment in input.Subjects)
        {
            var subject = slot.Subjects.FirstOrDefault(s => s.SubjectId == assignment.SubjectId);
            subject?.AssignTeacher(assignment.TeacherId);
        }

        await timetableRepository.UpdateAsync(timetable);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.Add)]
    public async Task AssignRoomsAsync(AssignRoomsDto input)
    {
        await EnsureCurrentUserCanAccessAsync(input.StandardId, input.DivisionId, "timetable-assign-rooms");
        var day = Enum.Parse<TimetableDayOfWeek>(input.Day, ignoreCase: true);
        var startTime = input.StartTime;
        var endTime = input.EndTime;

        var roomIds = input.Subjects
            .Where(s => s.RoomId.HasValue)
            .Select(s => s.RoomId!.Value)
            .ToList();
        if (roomIds.Count > 0)
        {
            await timetableManager.CheckRoomConflictAsync(
                input.StandardId, input.DivisionId, day, startTime, endTime, roomIds);
        }

        var timetable = await timetableRepository.FindByStandardAndDivisionAsync(
            input.StandardId, input.DivisionId)
            ?? throw new BusinessException(TimetableErrorCodes.TimetableNotFound);
        EnsureTimetableEditable(timetable);

        var slot = timetable.FindSlot(day, startTime, endTime)
            ?? throw new BusinessException(TimetableErrorCodes.TimetableSlotNotFound);

        foreach (var assignment in input.Subjects)
        {
            var subject = slot.Subjects.FirstOrDefault(s => s.SubjectId == assignment.SubjectId);
            subject?.AssignRoom(assignment.RoomId);
        }

        await timetableRepository.UpdateAsync(timetable);
    }
}
