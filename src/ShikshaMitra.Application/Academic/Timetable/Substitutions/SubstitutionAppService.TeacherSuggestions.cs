using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Common;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Timetable.Substitutions;

public partial class SubstitutionAppService
{
    public async Task<List<SuggestedTeacherDto>> GetSuggestedTeachersAsync(Guid id)
    {
        var entity = await substitutionRepository.GetAsync(id);
        return await BuildSuggestedTeachersAsync(
            entity.Date,
            entity.StartTime,
            entity.EndTime,
            entity.StandardId,
            entity.SubjectId,
            entity.OriginalTeacherId,
            entity.OriginalTeacherName,
            entity.DepartmentName,
            id,
            await ResolveAcademicMediumIdAsync(entity.SubjectId));
    }

    public async Task<SubstitutionCreateFormMetadataDto> GetCreateFormMetadataAsync(SubstitutionCreateFormMetadataInput input)
    {
        var subjectQuery = await subjectRepository.GetQueryableAsync();
        if (input.AcademicMediumId.HasValue && input.AcademicMediumId.Value != Guid.Empty)
        {
            subjectQuery = subjectQuery.Where(x => x.EducationMediumId == input.AcademicMediumId.Value);
        }

        var subjects = await AsyncExecuter.ToListAsync(subjectQuery);
        var scopedSubjectIds = subjects.Select(x => x.Id).ToHashSet();
        var assignedSubjectQuery = await assignedSubjectRepository.WithDetailsAsync(x => x.Teachers);
        if (input.AcademicMediumId.HasValue && input.AcademicMediumId.Value != Guid.Empty)
        {
            assignedSubjectQuery = assignedSubjectQuery.Where(x => scopedSubjectIds.Contains(x.SubjectId));
        }

        var assignedSubjects = await AsyncExecuter.ToListAsync(assignedSubjectQuery);
        var assignedStandardIds = assignedSubjects.Select(x => x.StandardId).Distinct().ToList();
        var assignedSubjectIds = assignedSubjects.Select(x => x.SubjectId).Distinct().ToList();
        var assignedTeacherUserIds = assignedSubjects
            .SelectMany(x => x.Teachers)
            .Select(x => x.TeacherId)
            .Distinct()
            .ToList();
        var standards = assignedStandardIds.Count > 0
            ? await standardRepository.GetListAsync(x => assignedStandardIds.Contains(x.Id))
            : [];
        var divisions = await divisionRepository.GetListAsync();
        subjects = subjects
            .Where(x => assignedSubjectIds.Contains(x.Id))
            .ToList();
        var rooms = await roomRepository.GetListAsync();
        var employees = assignedTeacherUserIds.Count > 0
            ? await employeeRepository.GetListAsync(x =>
                (assignedTeacherUserIds.Contains(x.Id) ||
                 (x.UserId.HasValue && assignedTeacherUserIds.Contains(x.UserId.Value))) &&
                (!x.EmployeeStatusType.HasValue || x.EmployeeStatusType == EmployeeStatusType.Active))
            : [];
        var employeeById = employees.ToDictionary(x => x.Id);
        var employeeByUserId = employees
            .Where(x => x.UserId.HasValue)
            .GroupBy(x => x.UserId!.Value)
            .ToDictionary(x => x.Key, x => x.First());
        var subjectById = subjects.ToDictionary(x => x.Id);

        return new SubstitutionCreateFormMetadataDto
        {
            Standards = standards
                .OrderBy(x => x.Name)
                .Select(x => new SubstitutionLookupOptionDto { Id = x.Id, Name = x.Name })
                .ToList(),
            Divisions = divisions
                .Where(x => assignedStandardIds.Count == 0 || assignedStandardIds.Contains(x.StandardId))
                .OrderBy(x => x.Name)
                .Select(x => new SubstitutionDivisionOptionDto
                {
                    Id = x.Id,
                    Name = x.Name,
                    StandardId = x.StandardId
                })
                .ToList(),
            Subjects = assignedSubjects
                .Where(x => subjectById.ContainsKey(x.SubjectId))
                .OrderBy(x => standards.FirstOrDefault(standard => standard.Id == x.StandardId)?.Name)
                .ThenBy(x => subjectById[x.SubjectId].Name)
                .Select(x =>
                {
                    var primaryTeacherId = x.Teachers.FirstOrDefault(t => t.TeacherType == SubjectTeacherType.Primary)?.TeacherId;
                    var primaryEmployee = primaryTeacherId.HasValue
                        ? employeeByUserId.GetValueOrDefault(primaryTeacherId.Value) ??
                          employeeById.GetValueOrDefault(primaryTeacherId.Value)
                        : null;
                    return new SubstitutionSubjectOptionDto
                    {
                        Id = x.SubjectId,
                        Name = subjectById[x.SubjectId].Name,
                        StandardId = x.StandardId,
                        AssignedSubjectId = x.Id,
                        PrimaryTeacherId = primaryEmployee?.Id,
                        PrimaryTeacherName = primaryEmployee?.EmployeeName
                    };
                })
                .ToList(),
            Teachers = employees
                .OrderBy(x => x.EmployeeName)
                .Select(x => new SubstitutionTeacherOptionDto
                {
                    Id = x.Id,
                    Name = x.EmployeeName,
                    DepartmentName = x.Department ?? string.Empty
                })
                .ToList(),
            Rooms = rooms
                .OrderBy(x => x.RoomName)
                .Select(x => new SubstitutionLookupOptionDto { Id = x.Id, Name = x.RoomName })
                .ToList()
        };
    }

    public async Task<List<SubstitutionLectureLookupDto>> GetLecturesAsync(SubstitutionLectureLookupInput input)
    {
        if (input.StandardId == Guid.Empty || input.DivisionId == Guid.Empty)
        {
            return [];
        }

        var tz = GetInstitutionTimeZone();
        var lectureDate = input.Date == default ? DateTimeOffset.Now : input.Date;
        var localLectureDate = TimeZoneInfo.ConvertTime(lectureDate, tz);
        var timetableDay = ToTimetableDay(localLectureDate.DayOfWeek);
        if (!timetableDay.HasValue)
        {
            return [];
        }

        var timetable = await timetableRepository.FindByStandardAndDivisionAsync(input.StandardId, input.DivisionId);
        if (timetable == null)
        {
            return [];
        }

        var standard = await standardRepository.FindAsync(input.StandardId);
        var division = await divisionRepository.FindAsync(input.DivisionId);
        var slots = timetable.Slots
            .Where(slot => slot.Day == timetableDay.Value && slot.SlotType == SlotType.Period)
            .ToList();
        var slotSubjects = slots.SelectMany(slot => slot.Subjects).ToList();
        var subjectIds = slotSubjects.Select(subject => subject.SubjectId).Distinct().ToArray();
        var roomIds = slotSubjects.Where(subject => subject.RoomId.HasValue)
            .Select(subject => subject.RoomId!.Value).Distinct().ToArray();
        var teacherIds = slotSubjects.Where(subject => subject.TeacherId.HasValue)
            .Select(subject => subject.TeacherId!.Value).Distinct().ToArray();
        var subjects = (await AsyncExecuter.ToListAsync((await subjectRepository.GetQueryableAsync())
            .Where(subject => Enumerable.Contains(subjectIds, subject.Id))
            .Select(subject => new { subject.Id, subject.Name }))).ToDictionary(subject => subject.Id);
        var rooms = (await AsyncExecuter.ToListAsync((await roomRepository.GetQueryableAsync())
            .Where(room => Enumerable.Contains(roomIds, room.Id))
            .Select(room => new { room.Id, room.RoomName }))).ToDictionary(room => room.Id);
        var employees = await AsyncExecuter.ToListAsync((await employeeRepository.GetQueryableAsync())
            .Where(employee => Enumerable.Contains(teacherIds, employee.Id) ||
                (employee.UserId.HasValue && Enumerable.Contains(teacherIds, employee.UserId.Value)))
            .Select(employee => new { employee.Id, employee.UserId, employee.FirstName, employee.LastName }));
        var employeesById = employees.ToDictionary(employee => employee.Id);
        var employeesByUserId = employees.Where(employee => employee.UserId.HasValue)
            .GroupBy(employee => employee.UserId!.Value).ToDictionary(group => group.Key, group => group.First());

        return slots
            .SelectMany(slot => slot.Subjects.Select(slotSubject =>
            {
                var subject = subjects.GetValueOrDefault(slotSubject.SubjectId);
                var teacher = slotSubject.TeacherId.HasValue
                    ? employeesById.GetValueOrDefault(slotSubject.TeacherId.Value) ??
                      employeesByUserId.GetValueOrDefault(slotSubject.TeacherId.Value)
                    : null;
                var room = slotSubject.RoomId.HasValue
                    ? rooms.GetValueOrDefault(slotSubject.RoomId.Value)
                    : null;

                return new SubstitutionLectureLookupDto
                {
                    TimetableId = timetable.Id,
                    TimetableSlotId = slot.Id,
                    SlotSubjectId = slotSubject.Id,
                    Period = $"Period {slot.Sequence}",
                    StartTime = slot.StartTime.ToString("HH:mm"),
                    EndTime = slot.EndTime.ToString("HH:mm"),
                    StandardId = timetable.StandardId,
                    ClassName = standard?.Name ?? string.Empty,
                    DivisionId = timetable.DivisionId,
                    DivisionName = division?.Name ?? string.Empty,
                    SubjectId = slotSubject.SubjectId,
                    SubjectName = subject?.Name ?? string.Empty,
                    OriginalTeacherId = teacher?.Id ?? slotSubject.TeacherId,
                    OriginalTeacherName = teacher == null ? string.Empty : string.Join(" ",
                        new[] { teacher.FirstName, teacher.LastName }.Where(part => !string.IsNullOrWhiteSpace(part))),
                    OriginalRoomId = slotSubject.RoomId,
                    RoomName = room?.RoomName ?? string.Empty
                };
            }))
            .OrderBy(x => x.StartTime)
            .ThenBy(x => x.SubjectName)
            .ToList();
    }

    public async Task<List<SuggestedTeacherDto>> GetSuggestedTeachersAsync(SuggestedTeacherInput input)
    {
        var date = NormalizeDate(input.Date == default ? DateTimeOffset.Now : input.Date);
        var start = string.IsNullOrWhiteSpace(input.StartTime)
            ? TimeOnly.MinValue
            : ParseTime(input.StartTime, "startTime");
        var end = string.IsNullOrWhiteSpace(input.EndTime)
            ? new TimeOnly(23, 59)
            : ParseTime(input.EndTime, "endTime");
        if (end <= start)
        {
            throw new UserFriendlyException("End time must be after start time.");
        }

        return await BuildSuggestedTeachersAsync(
            date,
            start,
            end,
            input.StandardId,
            input.SubjectId,
            input.OriginalTeacherId,
            input.OriginalTeacherName,
            input.DepartmentName ?? input.SubjectName,
            null,
            input.AcademicMediumId);
    }

    private async Task<SuggestedTeacherDto> EnsureSubstituteCanBeAssignedAsync(
        DateTime date,
        TimeOnly startTime,
        TimeOnly endTime,
        Guid? standardId,
        Guid? subjectId,
        Guid? originalTeacherId,
        string? originalTeacherName,
        string? departmentName,
        Guid? substituteTeacherId,
        string? substituteTeacherName,
        Guid? currentSubstitutionId,
        Guid? academicMediumId)
    {
        var suggestions = await BuildSuggestedTeachersAsync(
            date,
            startTime,
            endTime,
            standardId,
            subjectId,
            originalTeacherId,
            originalTeacherName,
            departmentName,
            currentSubstitutionId,
            academicMediumId);

        var selected = suggestions.FirstOrDefault(x =>
            // Names are not unique, so a chosen teacher is matched by ID and never by someone else's name.
            substituteTeacherId.HasValue
                ? x.TeacherId == substituteTeacherId
                : !string.IsNullOrWhiteSpace(substituteTeacherName) &&
                  string.Equals(x.TeacherName, substituteTeacherName, StringComparison.OrdinalIgnoreCase));

        if (selected == null)
        {
            throw new UserFriendlyException("Selected substitute teacher is inactive, unavailable, or not found.");
        }

        if (selected.HasConflict && selected.ConflictSeverity == "Hard Block")
        {
            throw new UserFriendlyException(selected.ConflictReason ?? "The selected teacher has a hard conflict.");
        }

        return selected;
    }

    private async Task EnsureAssignedRoomAvailableAsync(
        DateTime date,
        TimeOnly startTime,
        TimeOnly endTime,
        Guid? assignedRoomId,
        Guid? currentTimetableSlotId,
        Guid? currentSubstitutionId)
    {
        if (!assignedRoomId.HasValue)
        {
            return;
        }

        var duplicateSubstitution = await substitutionRepository.FirstOrDefaultAsync(x =>
            (!currentSubstitutionId.HasValue || x.Id != currentSubstitutionId.Value) &&
            x.Date == date &&
            Enumerable.Contains(ActiveAssignmentStatuses, x.Status) &&
            (x.AssignedRoomId == assignedRoomId.Value || x.OriginalRoomId == assignedRoomId.Value) &&
            x.StartTime < endTime &&
            x.EndTime > startTime);
        if (duplicateSubstitution != null)
        {
            throw new UserFriendlyException("Selected room already has an active substitution during this time.");
        }

        var timetableDay = ToTimetableDay(date.DayOfWeek);
        if (!timetableDay.HasValue)
        {
            return;
        }

        var timetables = await timetableRepository.GetQueryableAsync();
        var roomConflict = await AsyncExecuter.AnyAsync(timetables.Where(timetable =>
            timetable.Status == TimetableStatus.Published && timetable.Slots.Any(slot =>
                (!currentTimetableSlotId.HasValue || slot.Id != currentTimetableSlotId.Value) &&
                slot.Day == timetableDay.Value &&
                slot.SlotType == SlotType.Period &&
                slot.StartTime < endTime && slot.EndTime > startTime &&
                slot.Subjects.Any(subject => subject.RoomId == assignedRoomId.Value))));

        if (roomConflict)
        {
            throw new UserFriendlyException("Selected room is already booked in a published timetable during this time.");
        }
    }

    private async Task<List<SuggestedTeacherDto>> BuildSuggestedTeachersAsync(
        DateTime date,
        TimeOnly startTime,
        TimeOnly endTime,
        Guid? standardId,
        Guid? subjectId,
        Guid? originalTeacherId,
        string? originalTeacherName,
        string? departmentName,
        Guid? currentSubstitutionId,
        Guid? academicMediumId)
    {
        var effectiveAcademicMediumId = academicMediumId ?? await ResolveAcademicMediumIdAsync(subjectId);
        var contextTeacherUserIds = await GetTeacherUserIdsForAcademicMediumAsync(effectiveAcademicMediumId);
        var employeeQuery = (await employeeRepository.GetQueryableAsync()).Where(x =>
            !x.EmployeeStatusType.HasValue || x.EmployeeStatusType == EmployeeStatusType.Active);
        if (effectiveAcademicMediumId.HasValue && effectiveAcademicMediumId.Value != Guid.Empty)
        {
            var contextIds = contextTeacherUserIds.ToArray();
            employeeQuery = employeeQuery.Where(x => Enumerable.Contains(contextIds, x.Id) ||
                (x.UserId.HasValue && Enumerable.Contains(contextIds, x.UserId.Value)));
        }
        var employees = await AsyncExecuter.ToListAsync(employeeQuery);
        var sameDayQuery = (await substitutionRepository.GetQueryableAsync()).Where(x => x.Date == date);
        var workloadCounts = await ReadWorkloadCountsAsync(date, employees.SelectMany(employee => GetTeacherReferenceIds(employee, null)).Distinct().ToArray());
        var substitutionBlockRows = await AsyncExecuter.ToListAsync(sameDayQuery.Where(x =>
            x.SubstituteTeacherId.HasValue && (!currentSubstitutionId.HasValue || x.Id != currentSubstitutionId.Value) &&
            x.Status != SubstitutionStatus.Cancelled && x.Status != SubstitutionStatus.Rejected && x.Status != SubstitutionStatus.Expired &&
            x.StartTime < endTime && x.EndTime > startTime)
            .Select(x => new TeacherBlockingInterval(x.SubstituteTeacherId!.Value, x.StartTime, x.EndTime)));
        var substitutionBlocks = substitutionBlockRows.ToLookup(item => item.TeacherId);
        var availabilityRows = await availabilityRepository.GetListAsync(x =>
            x.AvailabilityDate == date &&
            !x.IsCancelled);
        var unavailable = new List<TeacherAvailability>();
        var attendanceShifts = await attendanceWindowResolver.LoadShiftsAsync(employees, DateOnly.FromDateTime(date), DateOnly.FromDateTime(date));
        foreach (var row in availabilityRows)
        {
            if (AttendanceAvailabilityWindowResolver.UsesRecordedWindow(row))
            {
                if (AttendanceAvailabilityWindowResolver.GetRecordedWindow(row) is { } recorded &&
                    recorded.Start < endTime && recorded.End > startTime)
                    unavailable.Add(row);

                continue;
            }

            var window = (Start: row.StartTime, End: row.EndTime);
            var usesConfiguredShift = false;
            if (row.SourceType == TeacherAvailabilitySource.Attendance)
            {
                var employee = ResolveEmployeeByTeacherReference(employees, row.TeacherId, row.TeacherName);
                if (employee != null)
                {
                    var assignment = attendanceShifts.SingleOrDefault(x => x.EmployeeId == employee.Id && x.Covers(DateOnly.FromDateTime(date)));
                    var shift = assignment == null ? null : EmployeeShiftResolver.Snapshot(assignment);
                    usesConfiguredShift = shift != null && shift.EndTime > shift.StartTime;
                    window = AttendanceAvailabilityWindowResolver.Resolve(
                        shift, row.IsFullDay, row.StartTime, row.EndTime);
                }
            }

            if ((row.IsFullDay && !usesConfiguredShift) ||
                (window.Start < endTime && window.End > startTime))
            {
                unavailable.Add(row);
            }
        }
        var schoolDate = DateOnly.FromDateTime(date);
        var absences = await approvedLeave.ReadAsync(schoolDate, schoolDate);
        var allocationTeacherUserIds = new HashSet<Guid>();
        if (subjectId.HasValue)
        {
            var assignedSubjectQuery = await assignedSubjectRepository.GetQueryableAsync();
            allocationTeacherUserIds = (await AsyncExecuter.ToListAsync(assignedSubjectQuery.Where(x =>
                    x.SubjectId == subjectId.Value &&
                    (!standardId.HasValue || x.StandardId == standardId.Value))
                .SelectMany(x => x.Teachers).Select(x => x.TeacherId).Distinct())).ToHashSet();
        }
        var timetableDay = ToTimetableDay(date.DayOfWeek);
        var candidateReferences = employees.SelectMany(employee => GetTeacherReferenceIds(employee, null)).Distinct().ToArray();
        var slotBlocks = await LoadTeacherSlotBlocksAsync(timetableDay, startTime, endTime, candidateReferences);

        return employees
            .Where(x =>
                (!originalTeacherId.HasValue || (x.Id != originalTeacherId.Value && x.UserId != originalTeacherId.Value)) &&
                !string.Equals(x.EmployeeName, originalTeacherName, StringComparison.OrdinalIgnoreCase) &&
                !absences.MayBeAway(x.Id, schoolDate, startTime, endTime) &&
                !unavailable.Any(row =>
                    row.TeacherId.HasValue
                        ? row.TeacherId == x.Id || row.TeacherId == x.UserId
                        : string.Equals(row.TeacherName, x.EmployeeName, StringComparison.OrdinalIgnoreCase)))
            .Select(employee =>
            {
                var workload = CountEmployeeWorkload(workloadCounts, employee);
                var todayCount = workload.Today;
                var blockingIntervals = substitutionBlocks[employee.Id]
                    .Select(x => (Start: x.StartTime, End: x.EndTime))
                    .Concat(slotBlocks[employee.Id]
                        .Concat(employee.UserId.HasValue ? slotBlocks[employee.UserId.Value] : [])
                        .Select(slot => (Start: slot.StartTime, End: slot.EndTime)))
                    .ToList();
                var freeSegments = GetFreeSegments(startTime, endTime, blockingIntervals);
                var bestSegment = freeSegments
                    .OrderByDescending(segment => GetMinutes(segment.Start, segment.End))
                    .FirstOrDefault();
                var hasFullConflict = bestSegment == default;
                var coverageMinutes = hasFullConflict ? 0 : GetMinutes(bestSegment.Start, bestSegment.End);
                var isFullCoverage = !hasFullConflict && bestSegment.Start <= startTime && bestSegment.End >= endTime;
                var isPartialCoverage = !hasFullConflict && !isFullCoverage;
                var assignedToSubject =
                    allocationTeacherUserIds.Contains(employee.Id) ||
                    (employee.UserId.HasValue && allocationTeacherUserIds.Contains(employee.UserId.Value));
                var sameDepartment = !string.IsNullOrWhiteSpace(employee.Department) &&
                    string.Equals(employee.Department, departmentName, StringComparison.OrdinalIgnoreCase);
                var canTeachSubject = assignedToSubject || sameDepartment;
                var score = 55 + (assignedToSubject ? 30 : sameDepartment ? 20 : 0) - (todayCount * 8) + (isFullCoverage ? 10 : 0);
                if (hasFullConflict)
                {
                    score = 0;
                }
                else if (isPartialCoverage)
                {
                    score = Math.Min(score, 70);
                }

                return new SuggestedTeacherDto
                {
                    TeacherId = employee.Id,
                    TeacherName = employee.EmployeeName,
                    DepartmentName = employee.Department ?? string.Empty,
                    CanTeachSubject = canTeachSubject,
                    HasConflict = hasFullConflict,
                    ConflictSeverity = hasFullConflict ? "Hard Block" : isPartialCoverage || !canTeachSubject ? "Warning" : "Clear",
                    ConflictReason = hasFullConflict
                        ? "Teacher is occupied or unavailable for the complete selected slot."
                        : isPartialCoverage
                            ? $"Teacher is free only from {bestSegment.Start:HH:mm} to {bestSegment.End:HH:mm}."
                            : canTeachSubject
                                ? null
                                : "Different department or subject expertise not confirmed.",
                    TodaySubstitutionCount = todayCount,
                    WeekSubstitutionCount = workload.Week,
                    MonthSubstitutionCount = workload.Month,
                    TodayTeachingLoad = 0,
                    FreePeriods = hasFullConflict ? 0 : 1,
                    LastDutyDate = null,
                    LoadStatus = todayCount >= 3 ? "High" : todayCount >= 1 ? "Medium" : "Low",
                    Score = Math.Clamp(score, 0, 100),
                    CoverageStartTime = hasFullConflict ? string.Empty : bestSegment.Start.ToString("HH:mm"),
                    CoverageEndTime = hasFullConflict ? string.Empty : bestSegment.End.ToString("HH:mm"),
                    CoverageMinutes = coverageMinutes,
                    IsFullSlotCoverage = isFullCoverage,
                    IsPartialCoverage = isPartialCoverage,
                    RecommendationReason = isPartialCoverage
                        ? $"Partial coverage available from {bestSegment.Start:HH:mm} to {bestSegment.End:HH:mm}."
                        : assignedToSubject
                            ? "Free during selected period and assigned to this subject in Subject Allocation."
                            : sameDepartment
                                ? "Free during selected period and department matches the subject."
                            : "Free during selected period; subject expertise should be reviewed."
                };
            })
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.TeacherName)
            .ToList();
    }
}
