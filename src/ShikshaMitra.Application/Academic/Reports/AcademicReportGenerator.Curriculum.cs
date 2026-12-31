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
    private async Task<AcademicReportPreviewDto> BuildChapterProgressReportAsync(
        IQueryable<AssignedSubject> query,
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "SubjectName", Label = "Subject Name" },
            new() { Id = "ChapterName", Label = "Chapter Name" },
            new() { Id = "Progress", Label = "Progress (%)" },
            new() { Id = "TeacherName", Label = "Teacher Name" }
        };

        var subjects = await asyncExecuter.ToListAsync(query);
        if (!subjects.Any())
        {
            payload.TotalCount = 0;
            return payload;
        }

        var (_, _, _, _, _, teachers) = await LoadLookupsAsync(includeTeachers: true);
        var chapterIds = subjects.SelectMany(x => x.Chapters.Select(c => c.Id)).ToList();
        var progressMap = await LoadChapterProgressAsync(chapterIds, request.Filters.DivisionIds);

        var rows = new List<Dictionary<string, string?>>();
        foreach (var s in subjects.OrderBy(x => x.Subject?.Name))
        {
            var teacher = s.Teachers.FirstOrDefault(t => t.TeacherType == SubjectTeacherType.Primary)
                           ?? s.Teachers.FirstOrDefault();
            var teacherName = teacher != null ? teachers.GetValueOrDefault(teacher.TeacherId, "—") : "—";

            foreach (var chapter in s.Chapters.OrderBy(c => c.ChapterNumber))
            {
                if (request.Filters.ChapterIds?.Any() == true && !request.Filters.ChapterIds.Contains(chapter.Id))
                {
                    continue;
                }

                var progress = progressMap.TryGetValue(chapter.Id, out var p) ? p.Progress : 0;
                rows.Add(new Dictionary<string, string?>
                {
                    { "SubjectName", s.Subject?.Name ?? "—" },
                    { "ChapterName", chapter.ChapterName },
                    { "Progress", $"{progress}%" },
                    { "TeacherName", teacherName }
                });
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

    private async Task<AcademicReportPreviewDto> BuildSubjectPrimaryTeacherReportAsync(
        IQueryable<AssignedSubject> query,
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "SubjectName", Label = "Subject Name" },
            new() { Id = "PrimaryTeacher", Label = "Primary Teacher" }
        };

        var subjects = await asyncExecuter.ToListAsync(query);
        var (_, _, _, _, _, teachers) = await LoadLookupsAsync(includeTeachers: true);
        var rows = subjects
            .OrderBy(subject => subject.Subject?.Name)
            .ThenBy(subject => subject.Standard?.Name)
            .Select(subject =>
            {
                var primaryTeacher = subject.Teachers.FirstOrDefault(
                    teacher => teacher.TeacherType == SubjectTeacherType.Primary);
                return new Dictionary<string, string?>
                {
                    { "SubjectName", subject.Subject?.Name ?? "—" },
                    {
                        "PrimaryTeacher",
                        primaryTeacher == null
                            ? "—"
                            : teachers.GetValueOrDefault(primaryTeacher.TeacherId, "—")
                    }
                };
            })
            .ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows
            ? rows
            : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildSubjectWiseChapterCoverageAsync(
        IQueryable<AssignedSubject> query,
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "SubjectName", Label = "Subject" },
            new() { Id = "TotalChapters", Label = "Total Chapters" },
            new() { Id = "CoveredChapters", Label = "Covered Chapters" },
            new() { Id = "RemainingChapters", Label = "Remaining Chapters" },
            new() { Id = "CoveragePercent", Label = "Coverage %" }
        };

        var subjects = await asyncExecuter.ToListAsync(query);
        var chapterIds = subjects.SelectMany(x => x.Chapters.Select(c => c.Id)).ToList();
        var progressMap = await LoadChapterProgressAsync(chapterIds, request.Filters.DivisionIds);

        var rows = subjects.OrderBy(x => x.Subject?.Name).Select(s =>
        {
            var total = s.Chapters.Count;
            var covered = s.Chapters.Count(c => progressMap.TryGetValue(c.Id, out var p) && p.Progress == 100);
            var remaining = total - covered;
            var coveragePct = total == 0 ? 0 : Math.Round((double)covered / total * 100, 2);
            return new Dictionary<string, string?>
            {
                { "SubjectName", s.Subject?.Name ?? "—" },
                { "TotalChapters", total.ToString() },
                { "CoveredChapters", covered.ToString() },
                { "RemainingChapters", remaining.ToString() },
                { "CoveragePercent", $"{coveragePct}%" }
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

    private async Task<AcademicReportPreviewDto> BuildChapterDescriptionSummaryAsync(
        IQueryable<AssignedSubject> query,
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "SubjectName", Label = "Subject" },
            new() { Id = "ChapterNumber", Label = "Chapter Number" },
            new() { Id = "ChapterName", Label = "Chapter Name" },
            new() { Id = "Description", Label = "Chapter Description" },
            new() { Id = "LearningObjectives", Label = "Learning Objectives" },
            new() { Id = "TotalTopics", Label = "Total Topics" }
        };

        var subjects = await asyncExecuter.ToListAsync(query);
        var rows = new List<Dictionary<string, string?>>();
        foreach (var s in subjects.OrderBy(x => x.Subject?.Name))
        {
            foreach (var chapter in s.Chapters.OrderBy(c => c.ChapterNumber))
            {
                if (request.Filters.ChapterIds?.Any() == true && !request.Filters.ChapterIds.Contains(chapter.Id))
                {
                    continue;
                }

                rows.Add(new Dictionary<string, string?>
                {
                    { "SubjectName", s.Subject?.Name ?? "—" },
                    { "ChapterNumber", chapter.ChapterNumber.ToString() },
                    { "ChapterName", chapter.ChapterName },
                    { "Description", System.Text.RegularExpressions.Regex.Replace(chapter.Description ?? string.Empty, "<.*?>", string.Empty) },
                    { "LearningObjectives", string.Empty },
                    { "TotalTopics", string.Empty }
                });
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

    private async Task<AcademicReportPreviewDto> BuildTimelineReportAsync(
        IQueryable<AssignedSubject> query,
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "SubjectName", Label = "Subject" },
            new() { Id = "ChapterName", Label = "Chapter" },
            new() { Id = "PlannedStartDate", Label = "Planned Start Date" },
            new() { Id = "PlannedEndDate", Label = "Planned End Date" },
            new() { Id = "ActualStartDate", Label = "Actual Start Date" },
            new() { Id = "ActualEndDate", Label = "Actual End Date" },
            new() { Id = "DelayDays", Label = "Delay Days" },
            new() { Id = "Status", Label = "Status" }
        };

        var subjects = await asyncExecuter.ToListAsync(query);
        var chapterIds = subjects.SelectMany(x => x.Chapters.Select(c => c.Id)).ToList();
        var progressMap = await LoadChapterProgressAsync(chapterIds, request.Filters.DivisionIds);

        var rows = new List<Dictionary<string, string?>>();
        foreach (var s in subjects.OrderBy(x => x.Subject?.Name))
        {
            foreach (var chapter in s.Chapters.OrderBy(c => c.ChapterStartTime))
            {
                progressMap.TryGetValue(chapter.Id, out var prog);
                var actualStart = prog.StartDate;
                var actualEnd = prog.CompletionDate;

                var delayDays = string.Empty;
                if (actualEnd.HasValue && actualEnd.Value > chapter.ChapterEndTime.DateTime)
                    delayDays = ((int)(actualEnd.Value - chapter.ChapterEndTime.DateTime).TotalDays).ToString();

                var status = prog.Progress == 100 ? "Completed"
                    : prog.Progress > 0 ? "In Progress"
                    : "Upcoming";

                rows.Add(new Dictionary<string, string?>
                {
                    { "SubjectName", s.Subject?.Name ?? "—" },
                    { "ChapterName", chapter.ChapterName },
                    { "PlannedStartDate", chapter.ChapterStartTime.ToString("dd-MM-yyyy") },
                    { "PlannedEndDate", chapter.ChapterEndTime.ToString("dd-MM-yyyy") },
                    { "ActualStartDate", actualStart.HasValue ? actualStart.Value.ToString("dd-MM-yyyy") : string.Empty },
                    { "ActualEndDate", actualEnd.HasValue ? actualEnd.Value.ToString("dd-MM-yyyy") : string.Empty },
                    { "DelayDays", delayDays },
                    { "Status", status }
                });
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

    private async Task<AcademicReportPreviewDto> BuildClassWiseChapterAssignmentAsync(
        IQueryable<AssignedSubject> query,
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "ClassName", Label = "Class" },
            new() { Id = "SubjectName", Label = "Subject" },
            new() { Id = "ChapterName", Label = "Chapter" },
            new() { Id = "AssignedTeacher", Label = "Assigned Teacher" },
            new() { Id = "AssignmentDate", Label = "Assignment Date" },
            new() { Id = "Status", Label = "Status" }
        };

        var subjects = await asyncExecuter.ToListAsync(query);
        var (_, _, _, _, _, teachers) = await LoadLookupsAsync(includeTeachers: true);
        var chapterIds = subjects.SelectMany(x => x.Chapters.Select(c => c.Id)).ToList();
        var progressMap = await LoadChapterProgressAsync(chapterIds, request.Filters.DivisionIds);

        var rows = new List<Dictionary<string, string?>>();
        foreach (var s in subjects.OrderBy(x => x.Standard?.Name).ThenBy(x => x.Subject?.Name))
        {
            var teacher = s.Teachers.FirstOrDefault(t => t.TeacherType == SubjectTeacherType.Primary)
                           ?? s.Teachers.FirstOrDefault();
            var teacherName = teacher != null ? teachers.GetValueOrDefault(teacher.TeacherId, "—") : "—";

            foreach (var chapter in s.Chapters.OrderBy(c => c.ChapterNumber))
            {
                progressMap.TryGetValue(chapter.Id, out var prog);
                var status = prog.Progress == 100 ? "Completed"
                    : prog.Progress > 0 ? "In Progress"
                    : "Upcoming";

                rows.Add(new Dictionary<string, string?>
                {
                    { "ClassName", s.Standard?.Name ?? "—" },
                    { "SubjectName", s.Subject?.Name ?? "—" },
                    { "ChapterName", chapter.ChapterName },
                    { "AssignedTeacher", teacherName },
                    { "AssignmentDate", chapter.CreationTime.ToString("dd-MM-yyyy") },
                    { "Status", status }
                });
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

    private async Task<AcademicReportPreviewDto> BuildCurriculumCompletionReportAsync(
        IQueryable<AssignedSubject> query,
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "ClassName", Label = "Class" },
            new() { Id = "SubjectName", Label = "Subject" },
            new() { Id = "TotalChapters", Label = "Total Chapters" },
            new() { Id = "CompletedChapters", Label = "Completed Chapters" },
            new() { Id = "CompletionPercent", Label = "Completion %" },
            new() { Id = "RemainingChapters", Label = "Remaining Chapters" }
        };

        var subjects = await asyncExecuter.ToListAsync(query);
        var chapterIds = subjects.SelectMany(x => x.Chapters.Select(c => c.Id)).ToList();
        var progressMap = await LoadChapterProgressAsync(chapterIds, request.Filters.DivisionIds);

        var rows = subjects.OrderBy(x => x.Standard?.Name).ThenBy(x => x.Subject?.Name).Select(s =>
        {
            var total = s.Chapters.Count;
            var completed = s.Chapters.Count(c => progressMap.TryGetValue(c.Id, out var p) && p.Progress == 100);
            var remaining = total - completed;
            var completionPct = total == 0 ? 0 : Math.Round((double)completed / total * 100, 2);
            return new Dictionary<string, string?>
            {
                { "ClassName", s.Standard?.Name ?? "—" },
                { "SubjectName", s.Subject?.Name ?? "—" },
                { "TotalChapters", total.ToString() },
                { "CompletedChapters", completed.ToString() },
                { "CompletionPercent", $"{completionPct}%" },
                { "RemainingChapters", remaining.ToString() }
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

    private async Task<AcademicReportPreviewDto> BuildChapterRevisionTrackerAsync(
        IQueryable<AssignedSubject> query,
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "SubjectName", Label = "Subject" },
            new() { Id = "ChapterName", Label = "Chapter" },
            new() { Id = "FirstCompletionDate", Label = "First Completion Date" },
            new() { Id = "RevisionCount", Label = "Revision Count" },
            new() { Id = "TeacherName", Label = "Teacher" }
        };

        var subjects = await asyncExecuter.ToListAsync(query);
        var (_, _, _, _, _, teachers) = await LoadLookupsAsync(includeTeachers: true);
        var chapterIds = subjects.SelectMany(x => x.Chapters.Select(c => c.Id)).ToList();
        var progressMap = await LoadChapterProgressAsync(chapterIds, request.Filters.DivisionIds);

        var rows = new List<Dictionary<string, string?>>();
        foreach (var s in subjects.OrderBy(x => x.Subject?.Name))
        {
            var teacher = s.Teachers.FirstOrDefault(t => t.TeacherType == SubjectTeacherType.Primary)
                           ?? s.Teachers.FirstOrDefault();
            var teacherName = teacher != null ? teachers.GetValueOrDefault(teacher.TeacherId, "—") : "—";

            foreach (var chapter in s.Chapters.OrderBy(c => c.ChapterNumber))
            {
                if (request.Filters.ChapterIds?.Any() == true && !request.Filters.ChapterIds.Contains(chapter.Id))
                {
                    continue;
                }

                progressMap.TryGetValue(chapter.Id, out var prog);
                var completionDate = prog.CompletionDate.HasValue
                    ? prog.CompletionDate.Value.ToString("dd-MM-yyyy")
                    : string.Empty;

                rows.Add(new Dictionary<string, string?>
                {
                    { "SubjectName", s.Subject?.Name ?? "—" },
                    { "ChapterName", chapter.ChapterName },
                    { "FirstCompletionDate", completionDate },
                    { "RevisionCount", string.Empty },
                    { "TeacherName", teacherName }
                });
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

    // ─── Timetable Reports ────────────────────────────────────────────────────
}
