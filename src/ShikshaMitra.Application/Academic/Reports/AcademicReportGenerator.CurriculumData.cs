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
    private async Task<(
        Dictionary<Guid, string> Standards,
        Dictionary<Guid, string> Divisions,
        Dictionary<Guid, string> Subjects,
        Dictionary<Guid, string> Rooms,
        Dictionary<Guid, string> RoomTypes,
        Dictionary<Guid, string> Teachers)> LoadLookupsAsync(
            bool includeStandards = false,
            bool includeDivisions = false,
            bool includeSubjects = false,
            bool includeRooms = false,
            bool includeRoomTypes = false,
            bool includeTeachers = false)
    {
        Dictionary<Guid, string> standards = [];
        Dictionary<Guid, string> divisions = [];
        Dictionary<Guid, string> subjects = [];
        Dictionary<Guid, string> rooms = [];
        Dictionary<Guid, string> roomTypeMap = [];
        Dictionary<Guid, string> teachers = [];

        if (includeStandards)
        {
            var query = await standardRepository.GetQueryableAsync();
            var names = await asyncExecuter.ToListAsync(query.Select(s => new { s.Id, s.Name }));
            standards = names.ToDictionary(s => s.Id, s => s.Name);
        }

        if (includeDivisions)
        {
            var query = await divisionRepository.GetQueryableAsync();
            var names = await asyncExecuter.ToListAsync(query.Select(d => new { d.Id, d.Name }));
            divisions = names.ToDictionary(d => d.Id, d => d.Name);
        }

        if (includeSubjects)
        {
            var query = await subjectRepository.GetQueryableAsync();
            var names = await asyncExecuter.ToListAsync(query.Select(s => new { s.Id, s.Name }));
            subjects = names.ToDictionary(s => s.Id, s => s.Name);
        }

        if (includeRooms || includeRoomTypes)
        {
            var query = await roomRepository.GetQueryableAsync();
            var roomList = await asyncExecuter.ToListAsync(query.Select(r => new { r.Id, r.RoomName, r.RoomTypeId }));
            if (includeRooms)
            {
                rooms = roomList.ToDictionary(r => r.Id, r => r.RoomName);
            }

            if (includeRoomTypes)
            {
                var typeQuery = await roomTypeRepository.GetQueryableAsync();
                var types = await asyncExecuter.ToListAsync(typeQuery.Select(rt => new { rt.Id, rt.RoomTypeName }));
                var roomTypes = types.ToDictionary(rt => rt.Id, rt => rt.RoomTypeName);
                roomTypeMap = roomList.ToDictionary(r => r.Id, r => roomTypes.GetValueOrDefault(r.RoomTypeId, "—"));
            }
        }

        if (includeTeachers)
        {
            var query = await employeeRepository.GetQueryableAsync();
            var employees = await asyncExecuter.ToListAsync(query.Select(e => new { e.Id, e.FirstName, e.LastName }));
            // Match Employee.EmployeeName, including existing whitespace in nonblank name parts.
            teachers = employees.ToDictionary(e => e.Id,
                e => string.Join(" ", new[] { e.FirstName, e.LastName }.Where(part => !string.IsNullOrWhiteSpace(part))));
        }

        return (standards, divisions, subjects, rooms, roomTypeMap, teachers);
    }

    private async Task<Dictionary<Guid, (int Progress, DateTime? StartDate, DateTime? CompletionDate)>> LoadChapterProgressAsync(
        List<Guid> chapterIds,
        List<Guid>? divisionIds)
    {
        if (!chapterIds.Any())
            return [];

        var progressQuery = await chapterProgressRepository.GetQueryableAsync();
        progressQuery = progressQuery.Where(p => chapterIds.Contains(p.ChapterId));

        if (divisionIds?.Any() == true)
            progressQuery = progressQuery.Where(p => divisionIds.Contains(p.DivisionId));

        var progress = await asyncExecuter.ToListAsync(progressQuery
            .GroupBy(p => p.ChapterId)
            .Select(group => new
            {
                ChapterId = group.Key,
                AverageProgress = group.Average(p => p.Progress),
                StartDate = group.Min(p => p.StartDate),
                CompletionDate = group.Max(p => p.CompletionDate)
            }));

        return progress.ToDictionary(p => p.ChapterId, p => (
            Progress: (int)Math.Round(p.AverageProgress),
            p.StartDate,
            p.CompletionDate));
    }

    // ─── Exam Reports ─────────────────────────────────────────────────────────
}
