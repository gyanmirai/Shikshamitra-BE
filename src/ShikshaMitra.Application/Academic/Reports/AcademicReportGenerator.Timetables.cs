using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Academic.Reports;

public partial class AcademicReportGenerator
{
    private async Task<AcademicReportPreviewDto> BuildClasswiseTimetableAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Day", Label = "Day" },
            new() { Id = "Period", Label = "Period" },
            new() { Id = "StartTime", Label = "Start Time" },
            new() { Id = "EndTime", Label = "End Time" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Teacher", Label = "Teacher" },
            new() { Id = "Room", Label = "Room" },
            new() { Id = "Status", Label = "Status" }
        };

        var (standards, divisions, subjects, rooms, _, teachers) = await LoadLookupsAsync(
            includeStandards: true, includeDivisions: true, includeSubjects: true, includeRooms: true, includeTeachers: true);

        var timetableQuery = await timetableRepository.GetQueryableAsync();
        if (request.Filters.ClassIds?.Any() == true)
            timetableQuery = timetableQuery.Where(t => request.Filters.ClassIds.Contains(t.StandardId));
        if (request.Filters.DivisionIds?.Any() == true)
            timetableQuery = timetableQuery.Where(t => request.Filters.DivisionIds.Contains(t.DivisionId));

        var timetableIds = await asyncExecuter.ToListAsync(timetableQuery.Select(t => t.Id));
        var timetables = await timetableRepository.WithDetailsAsync();
        var timetableList = await asyncExecuter.ToListAsync(timetables.Where(t => timetableIds.Contains(t.Id)));

        var rows = new List<Dictionary<string, string?>>();
        foreach (var tt in timetableList.OrderBy(t => standards.GetValueOrDefault(t.StandardId, "")).ThenBy(t => divisions.GetValueOrDefault(t.DivisionId, "")))
        {
            foreach (var slot in tt.Slots.Where(s => s.SlotType == SlotType.Period).OrderBy(s => s.Day).ThenBy(s => s.Sequence))
            {
                var startTime = slot.StartTime.ToString("HH:mm");
                var endTime = slot.EndTime.ToString("HH:mm");
                var periodLabel = $"Period {slot.Sequence}";
                if (!slot.Subjects.Any())
                {
                    rows.Add(new()
                    {
                        { "Day", slot.Day.ToString() }, { "Period", periodLabel },
                        { "StartTime", startTime }, { "EndTime", endTime },
                        { "Subject", "—" }, { "Teacher", "—" }, { "Room", "—" }, { "Status", "Free" }
                    });
                    continue;
                }
                foreach (var s in slot.Subjects)
                {
                    rows.Add(new()
                    {
                        { "Day", slot.Day.ToString() }, { "Period", periodLabel },
                        { "StartTime", startTime }, { "EndTime", endTime },
                        { "Subject", subjects.GetValueOrDefault(s.SubjectId, "—") },
                        { "Teacher", s.TeacherId.HasValue ? teachers.GetValueOrDefault(s.TeacherId.Value, "—") : "—" },
                        { "Room", s.RoomId.HasValue ? rooms.GetValueOrDefault(s.RoomId.Value, "—") : "—" },
                        { "Status", "Scheduled" }
                    });
                }
            }
        }

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows
            ? rows
            : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildTeacherwiseTimetableAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "TeacherName", Label = "Teacher Name" },
            new() { Id = "Day", Label = "Day" },
            new() { Id = "Period", Label = "Period" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "Room", Label = "Room" },
            new() { Id = "StartTime", Label = "Start Time" },
            new() { Id = "EndTime", Label = "End Time" }
        };

        var (standards, divisions, subjects, rooms, _, teachers) = await LoadLookupsAsync(
            includeStandards: true, includeDivisions: true, includeSubjects: true, includeRooms: true, includeTeachers: true);

        var timetableQuery = await timetableRepository.GetQueryableAsync();
        var timetableIds = await asyncExecuter.ToListAsync(timetableQuery.Select(t => t.Id));
        var timetables = await timetableRepository.WithDetailsAsync();
        var timetableList = await asyncExecuter.ToListAsync(timetables.Where(t => timetableIds.Contains(t.Id)));

        var rows = new List<Dictionary<string, string?>>();
        foreach (var tt in timetableList)
        {
            var className = standards.GetValueOrDefault(tt.StandardId, "—");
            var divisionName = divisions.GetValueOrDefault(tt.DivisionId, "—");
            foreach (var slot in tt.Slots.Where(s => s.SlotType == SlotType.Period).OrderBy(s => s.Day).ThenBy(s => s.Sequence))
            {
                foreach (var s in slot.Subjects)
                {
                    if (!s.TeacherId.HasValue) continue;
                    if (request.Filters.TeacherIds?.Any() == true && !request.Filters.TeacherIds.Contains(s.TeacherId.Value))
                        continue;
                    rows.Add(new()
                    {
                        { "TeacherName", teachers.GetValueOrDefault(s.TeacherId.Value, "—") },
                        { "Day", slot.Day.ToString() },
                        { "Period", $"Period {slot.Sequence}" },
                        { "Subject", subjects.GetValueOrDefault(s.SubjectId, "—") },
                        { "Class", className },
                        { "Division", divisionName },
                        { "Room", s.RoomId.HasValue ? rooms.GetValueOrDefault(s.RoomId.Value, "—") : "—" },
                        { "StartTime", slot.StartTime.ToString("HH:mm") },
                        { "EndTime", slot.EndTime.ToString("HH:mm") }
                    });
                }
            }
        }

        rows = rows.OrderBy(r => r["TeacherName"]).ThenBy(r => r["Day"]).ThenBy(r => r["Period"]).ToList();
        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows
            ? rows
            : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildRoomUtilizationAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        // Aggregated per-room summary: RoomNumber, RoomType, Total/Utilized/Free periods
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "RoomNumber", Label = "Room Number" },
            new() { Id = "RoomType", Label = "Room Type" },
            new() { Id = "TotalAvailablePeriods", Label = "Total Available Periods" },
            new() { Id = "UtilizedPeriods", Label = "Utilized Periods" },
            new() { Id = "FreePeriods", Label = "Free Periods" }
        };

        var (_, _, _, rooms, roomTypeMap, _) = await LoadLookupsAsync(includeRooms: true, includeRoomTypes: true);

        var timetableQuery = await timetableRepository.GetQueryableAsync();
        var timetableIds = await asyncExecuter.ToListAsync(timetableQuery.Select(t => t.Id));
        var timetables = await timetableRepository.WithDetailsAsync();
        var timetableList = await asyncExecuter.ToListAsync(timetables.Where(t => timetableIds.Contains(t.Id)));

        // Count total Period slots across all timetables
        var totalPeriodSlots = timetableList.Sum(tt => tt.Slots.Count(s => s.SlotType == SlotType.Period));

        // Count how many times each room is assigned across all period slots
        var utilizedByRoom = timetableList
            .SelectMany(tt => tt.Slots.Where(s => s.SlotType == SlotType.Period))
            .SelectMany(slot => slot.Subjects.Where(s => s.RoomId.HasValue).Select(s => s.RoomId!.Value))
            .GroupBy(roomId => roomId)
            .ToDictionary(g => g.Key, g => g.Count());

        // Filter rooms if RoomIds filter provided
        var roomIds = rooms.Keys.AsEnumerable();
        if (request.Filters.RoomIds?.Any() == true)
            roomIds = roomIds.Where(id => request.Filters.RoomIds.Contains(id));

        var rows = roomIds.OrderBy(id => rooms.GetValueOrDefault(id, ""))
            .Select(roomId =>
            {
                var utilized = utilizedByRoom.GetValueOrDefault(roomId, 0);
                var free = totalPeriodSlots - utilized;
                return new Dictionary<string, string?>
                {
                    { "RoomNumber", rooms.GetValueOrDefault(roomId, "—") },
                    { "RoomType", roomTypeMap.GetValueOrDefault(roomId, "—") },
                    { "TotalAvailablePeriods", totalPeriodSlots.ToString() },
                    { "UtilizedPeriods", utilized.ToString() },
                    { "FreePeriods", free.ToString() }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows
            ? rows
            : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildSubjectwiseTimetableDistributionAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "TotalPeriodsAssigned", Label = "Total Periods Assigned" },
            new() { Id = "WeeklyAllocation", Label = "Weekly Allocation" },
            new() { Id = "AssignedTeachers", Label = "Assigned Teachers" }
        };

        var (standards, divisions, subjects, _, _, teachers) = await LoadLookupsAsync(
            includeStandards: true, includeDivisions: true, includeSubjects: true, includeTeachers: true);

        var timetableQuery = await timetableRepository.GetQueryableAsync();
        if (request.Filters.ClassIds?.Any() == true)
            timetableQuery = timetableQuery.Where(t => request.Filters.ClassIds.Contains(t.StandardId));
        if (request.Filters.DivisionIds?.Any() == true)
            timetableQuery = timetableQuery.Where(t => request.Filters.DivisionIds.Contains(t.DivisionId));
        var timetableIds = await asyncExecuter.ToListAsync(timetableQuery.Select(t => t.Id));
        var timetables = await timetableRepository.WithDetailsAsync();
        var timetableList = await asyncExecuter.ToListAsync(timetables.Where(t => timetableIds.Contains(t.Id)));

        // Group per (timetable, subject) → count periods, collect distinct teachers
        var groups = timetableList
            .SelectMany(tt => tt.Slots.Where(s => s.SlotType == SlotType.Period)
                .SelectMany(slot => slot.Subjects.Select(sub => new
                {
                    StandardId = tt.StandardId,
                    DivisionId = tt.DivisionId,
                    sub.SubjectId,
                    TeacherId = sub.TeacherId
                })))
            .GroupBy(x => new { x.StandardId, x.DivisionId, x.SubjectId })
            .Select(g => new
            {
                Subject = subjects.GetValueOrDefault(g.Key.SubjectId, "—"),
                Class = standards.GetValueOrDefault(g.Key.StandardId, "—"),
                Division = divisions.GetValueOrDefault(g.Key.DivisionId, "—"),
                TotalPeriods = g.Count(),
                AssignedTeachers = string.Join(", ", g
                    .Where(x => x.TeacherId.HasValue)
                    .Select(x => teachers.GetValueOrDefault(x.TeacherId!.Value, "—"))
                    .Distinct()
                    .OrderBy(t => t))
            }).ToList();

        if (request.Filters.SubjectIds?.Any() == true)
        {
            var subjectNames = request.Filters.SubjectIds.Select(id => subjects.GetValueOrDefault(id, "")).ToHashSet();
            groups = groups.Where(g => subjectNames.Contains(g.Subject)).ToList();
        }

        var rows = groups.OrderBy(g => g.Subject).ThenBy(g => g.Class).ThenBy(g => g.Division)
            .Select(g => new Dictionary<string, string?>
            {
                { "Subject", g.Subject },
                { "Class", g.Class },
                { "Division", g.Division },
                { "TotalPeriodsAssigned", g.TotalPeriods.ToString() },
                { "WeeklyAllocation", g.TotalPeriods.ToString() },
                { "AssignedTeachers", g.AssignedTeachers.Length > 0 ? g.AssignedTeachers : "—" }
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows
            ? rows
            : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildFreePeriodsAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Day", Label = "Day" },
            new() { Id = "Period", Label = "Period" },
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Teacher", Label = "Teacher" },
            new() { Id = "Room", Label = "Room" },
            new() { Id = "Reason", Label = "Reason" },
            new() { Id = "Status", Label = "Status" }
        };

        var (standards, divisions, _, _, _, _) = await LoadLookupsAsync(includeStandards: true, includeDivisions: true);

        var timetableQuery = await timetableRepository.GetQueryableAsync();
        if (request.Filters.ClassIds?.Any() == true)
            timetableQuery = timetableQuery.Where(t => request.Filters.ClassIds.Contains(t.StandardId));
        if (request.Filters.DivisionIds?.Any() == true)
            timetableQuery = timetableQuery.Where(t => request.Filters.DivisionIds.Contains(t.DivisionId));

        var timetableIds = await asyncExecuter.ToListAsync(timetableQuery.Select(t => t.Id));
        var timetables = await timetableRepository.WithDetailsAsync();
        var timetableList = await asyncExecuter.ToListAsync(timetables.Where(t => timetableIds.Contains(t.Id)));

        var rows = new List<Dictionary<string, string?>>();
        foreach (var tt in timetableList)
        {
            var classDiv = $"{standards.GetValueOrDefault(tt.StandardId, "—")} {divisions.GetValueOrDefault(tt.DivisionId, "")}".Trim();
            foreach (var slot in tt.Slots.Where(s => s.SlotType == SlotType.Period && !s.Subjects.Any())
                                         .OrderBy(s => s.Day).ThenBy(s => s.Sequence))
            {
                rows.Add(new()
                {
                    { "Day", slot.Day.ToString() },
                    { "Period", $"Period {slot.Sequence} ({slot.StartTime:HH:mm}–{slot.EndTime:HH:mm})" },
                    { "Class", classDiv },
                    { "Teacher", "—" },
                    { "Room", "—" },
                    { "Reason", string.Empty },
                    { "Status", "Free" }
                });
            }
        }

        rows = rows.OrderBy(r => r["Class"]).ThenBy(r => r["Day"]).ThenBy(r => r["Period"]).ToList();
        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows
            ? rows
            : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildTimetableChangeLogAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        // Change log uses timetable-level audit fields; slot-level Change Reason / Previous/New Schedule
        // have no entity backing yet — those columns are rendered blank.
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "ChangeDate", Label = "Change Date" },
            new() { Id = "ChangedBy", Label = "Changed By" },
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Teacher", Label = "Teacher" },
            new() { Id = "PreviousSchedule", Label = "Previous Schedule" },
            new() { Id = "NewSchedule", Label = "New Schedule" },
            new() { Id = "ChangeReason", Label = "Change Reason" }
        };

        var (standards, divisions, _, _, _, teachers) = await LoadLookupsAsync(
            includeStandards: true, includeDivisions: true, includeTeachers: true);

        var timetableQuery = await timetableRepository.GetQueryableAsync();
        if (request.Filters.ClassIds?.Any() == true)
            timetableQuery = timetableQuery.Where(t => request.Filters.ClassIds.Contains(t.StandardId));
        if (request.Filters.DivisionIds?.Any() == true)
            timetableQuery = timetableQuery.Where(t => request.Filters.DivisionIds.Contains(t.DivisionId));

        var timetableList = await asyncExecuter.ToListAsync(
            timetableQuery.Where(t => t.LastModificationTime != null)
                          .OrderByDescending(t => t.LastModificationTime));

        var rows = timetableList.Select(tt => new Dictionary<string, string?>
        {
            { "ChangeDate", tt.LastModificationTime!.Value.ToString("dd MMM yyyy, HH:mm") },
            { "ChangedBy", tt.LastModifierId.HasValue ? teachers.GetValueOrDefault(tt.LastModifierId.Value, "—") : "—" },
            { "Class", standards.GetValueOrDefault(tt.StandardId, "—") },
            { "Division", divisions.GetValueOrDefault(tt.DivisionId, "—") },
            { "Subject", string.Empty },
            { "Teacher", string.Empty },
            { "PreviousSchedule", string.Empty },
            { "NewSchedule", string.Empty },
            { "ChangeReason", string.Empty }
        }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows
            ? rows
            : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }
}
