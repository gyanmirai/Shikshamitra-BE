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
    private static IEnumerable<(Guid DivisionId, DateTime DueDate)> GetHomeworkSchedules(HomeworkAssignmentEntity hw)
    {
        if (hw.DivisionSchedules.Any())
            return hw.DivisionSchedules.Select(ds => (ds.DivisionId, ds.DueDate));
        if (hw.DivisionId.HasValue && hw.DueDate.HasValue)
            return new[] { (hw.DivisionId.Value, hw.DueDate.Value) };
        return [];
    }

    private async Task<(
        List<HomeworkAssignmentEntity> Homeworks,
        Dictionary<Guid, string> Subjects,
        Dictionary<Guid, string> Standards,
        Dictionary<Guid, string> Divisions,
        Dictionary<Guid, string> TeacherByUserId,
        List<StudentSubmissionEntity> Submissions)> LoadHomeworkContextAsync(AcademicReportFilterDto filters)
    {
        var hwQuery = await homeworkRepository.WithDetailsAsync(h => h.DivisionSchedules);

        if (filters.FromDate.HasValue)
            hwQuery = hwQuery.Where(h => h.CreationTime >= filters.FromDate.Value);
        if (filters.ToDate.HasValue)
            hwQuery = hwQuery.Where(h => h.CreationTime < filters.ToDate.Value.AddDays(1));
        if (filters.ClassIds?.Any() == true)
            hwQuery = hwQuery.Where(h => filters.ClassIds.Contains(h.StandardId));
        if (filters.SubjectIds?.Any() == true)
            hwQuery = hwQuery.Where(h => filters.SubjectIds.Contains(h.SubjectId));

        if (filters.TeacherIds?.Any() == true)
        {
            var empQ = await employeeRepository.GetQueryableAsync();
            var teacherUserIds = await asyncExecuter.ToListAsync(
                empQ.Where(e => filters.TeacherIds.Contains(e.Id) && e.UserId != null)
                    .Select(e => e.UserId!.Value));
            hwQuery = teacherUserIds.Any()
                ? hwQuery.Where(h => h.CreatorId.HasValue && teacherUserIds.Contains(h.CreatorId.Value))
                : hwQuery.Where(h => false);
        }

        var homeworks = await asyncExecuter.ToListAsync(hwQuery);

        if (filters.DivisionIds?.Any() == true)
        {
            homeworks = homeworks
                .Where(h => (h.DivisionId.HasValue && filters.DivisionIds.Contains(h.DivisionId.Value))
                         || h.DivisionSchedules.Any(ds => filters.DivisionIds.Contains(ds.DivisionId)))
                .ToList();
        }

        var subjects = (await subjectRepository.GetListAsync()).ToDictionary(s => s.Id, s => s.Name);
        var standards = (await standardRepository.GetListAsync()).ToDictionary(s => s.Id, s => s.Name);
        var divisions = (await divisionRepository.GetListAsync()).ToDictionary(d => d.Id, d => d.Name);

        var empQuery = await employeeRepository.GetQueryableAsync();
        var employees = await asyncExecuter.ToListAsync(empQuery.Where(e => e.UserId != null));
        var teacherByUserId = employees.ToDictionary(e => e.UserId!.Value, e => e.EmployeeName);

        var hwIds = homeworks.Select(h => h.Id).ToList();
        List<StudentSubmissionEntity> submissions = [];
        if (hwIds.Any())
        {
            var subQ = await GetEligibleLearningSubmissionsAsync(filters, assignments: false);
            subQ = subQ.Where(s => s.HomeworkAssignmentId.HasValue && hwIds.Contains(s.HomeworkAssignmentId.Value));
            if (filters.DivisionIds?.Any() == true)
                subQ = subQ.Where(s => filters.DivisionIds.Contains(s.DivisionId));
            if (filters.StudentIds?.Any() == true)
                subQ = subQ.Where(s => filters.StudentIds.Contains(s.StudentId));
            submissions = await asyncExecuter.ToListAsync(subQ);
        }

        return (homeworks, subjects, standards, divisions, teacherByUserId, submissions);
    }

    private async Task<AcademicReportPreviewDto> BuildDailyHomeworkReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "HomeworkDate", Label = "Homework Date" },
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "HomeworkTitle", Label = "Homework Title" },
            new() { Id = "AssignedBy", Label = "Assigned By" },
            new() { Id = "DueDate", Label = "Due Date" },
            new() { Id = "TotalStudents", Label = "Total Students" },
            new() { Id = "SubmissionCount", Label = "Submission Count" },
            new() { Id = "Status", Label = "Status" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!homeworks.Any()) { payload.TotalCount = 0; return payload; }

        var submissionsByHw = submissions
            .GroupBy(s => (s.HomeworkAssignmentId!.Value, s.DivisionId))
            .ToDictionary(g => g.Key, g => g.ToList());

        // Load student counts per division
        var schedules = await LoadLearningPreviewScheduleKeysAsync(request.Filters, false);
        var studentCountMap = await ReadLearningScheduleStudentCountsAsync(schedules);

        var rows = new List<Dictionary<string, string?>>();
        foreach (var hw in homeworks.OrderBy(h => h.CreationTime))
        {
            var className = standards.GetValueOrDefault(hw.StandardId, "—");
            var subjectName = subjects.GetValueOrDefault(hw.SubjectId, "—");
            var assignedBy = hw.CreatorId.HasValue ? teacherByUserId.GetValueOrDefault(hw.CreatorId.Value, "—") : "—";

            foreach (var (divId, dueDate) in GetHomeworkSchedules(hw))
            {
                var divName = divisions.GetValueOrDefault(divId, "—");
                var totalStudents = studentCountMap.GetValueOrDefault((hw.Id, divId), 0);
                var subs = submissionsByHw.GetValueOrDefault((hw.Id, divId), new());
                var submittedCount = subs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.Late or SubmissionStatus.Reviewed
                    or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);

                rows.Add(new Dictionary<string, string?>
                {
                    { "HomeworkDate", hw.CreationTime.ToString("yyyy-MM-dd") },
                    { "Class", className },
                    { "Division", divName },
                    { "Subject", subjectName },
                    { "HomeworkTitle", hw.Title },
                    { "AssignedBy", assignedBy },
                    { "DueDate", dueDate.ToString("yyyy-MM-dd") },
                    { "TotalStudents", totalStudents.ToString() },
                    { "SubmissionCount", submittedCount.ToString() },
                    { "Status", hw.Status.ToString() }
                });
            }
        }

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildClasswiseHomeworkReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "HomeworkTitle", Label = "Homework Title" },
            new() { Id = "AssignedDate", Label = "Assigned Date" },
            new() { Id = "DueDate", Label = "Due Date" },
            new() { Id = "Teacher", Label = "Teacher" },
            new() { Id = "SubmissionRate", Label = "Submission Rate (%)" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!homeworks.Any()) { payload.TotalCount = 0; return payload; }

        var submissionsByHw = submissions
            .GroupBy(s => (s.HomeworkAssignmentId!.Value, s.DivisionId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var schedules = await LoadLearningPreviewScheduleKeysAsync(request.Filters, false);
        var studentCountMap = await ReadLearningScheduleStudentCountsAsync(schedules);

        var rows = new List<Dictionary<string, string?>>();
        foreach (var hw in homeworks.OrderBy(h => h.StandardId).ThenBy(h => h.SubjectId))
        {
            var className = standards.GetValueOrDefault(hw.StandardId, "—");
            var subjectName = subjects.GetValueOrDefault(hw.SubjectId, "—");
            var teacher = hw.CreatorId.HasValue ? teacherByUserId.GetValueOrDefault(hw.CreatorId.Value, "—") : "—";

            foreach (var (divId, dueDate) in GetHomeworkSchedules(hw))
            {
                var total = studentCountMap.GetValueOrDefault((hw.Id, divId), 0);
                var subs = submissionsByHw.GetValueOrDefault((hw.Id, divId), new());
                var submitted = subs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.Late or SubmissionStatus.Reviewed
                    or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                var rate = total > 0 ? Math.Round((double)submitted / total * 100, 2) : 0;

                rows.Add(new Dictionary<string, string?>
                {
                    { "Class", className },
                    { "Subject", subjectName },
                    { "HomeworkTitle", hw.Title },
                    { "AssignedDate", hw.CreationTime.ToString("yyyy-MM-dd") },
                    { "DueDate", dueDate.ToString("yyyy-MM-dd") },
                    { "Teacher", teacher },
                    { "SubmissionRate", $"{rate}%" }
                });
            }
        }

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildSubjectwiseHomeworkReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "StudentCount", Label = "Student Count" },
            new() { Id = "HomeworkCount", Label = "Homework Count" },
            new() { Id = "AssignedTeacher", Label = "Assigned Teacher" },
            new() { Id = "AverageSubmissionRate", Label = "Average Submission Rate" },
            new() { Id = "CompletionRate", Label = "Completion Rate" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!homeworks.Any()) { payload.TotalCount = 0; return payload; }

        var submissionsByHw = submissions
            .GroupBy(s => s.HomeworkAssignmentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var schedules = await LoadLearningPreviewScheduleKeysAsync(request.Filters, false);
        var studentCountMap = await ReadLearningScheduleStudentCountsAsync(schedules);

        var rows = homeworks
            .GroupBy(h => h.SubjectId)
            .OrderBy(g => subjects.GetValueOrDefault(g.Key, ""))
            .Select(g =>
            {
                var subjectName = subjects.GetValueOrDefault(g.Key, "—");
                var hwList = g.ToList();
                var hwIds = hwList.Select(h => h.Id).ToHashSet();
                var subs = submissions.Where(s => s.HomeworkAssignmentId.HasValue && hwIds.Contains(s.HomeworkAssignmentId.Value)).ToList();
                var studentCount = subs.Select(s => s.StudentId).Distinct().Count();
                var teachers = hwList
                    .Where(h => h.CreatorId.HasValue)
                    .Select(h => teacherByUserId.GetValueOrDefault(h.CreatorId!.Value, ""))
                    .Distinct()
                    .Where(t => !string.IsNullOrEmpty(t))
                    .ToList();

                // Per-homework submission rates
                var rates = hwList.Select(hw =>
                {
                    var hwSubs = submissionsByHw.GetValueOrDefault(hw.Id, new());
                    var total = GetHomeworkSchedules(hw).Sum(x => studentCountMap.GetValueOrDefault((hw.Id, x.DivisionId), 0));
                    var submitted = hwSubs.Count(s => s.Status is SubmissionStatus.Submitted
                        or SubmissionStatus.Late or SubmissionStatus.Reviewed
                        or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                    return total > 0 ? (double)submitted / total * 100 : 0;
                }).ToList();

                var avgRate = rates.Any() ? Math.Round(rates.Average(), 2) : 0;
                var totalAssigned = subs.Count;
                var totalSubmitted = subs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.Late or SubmissionStatus.Reviewed
                    or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                var completionRate = totalAssigned > 0 ? Math.Round((double)totalSubmitted / totalAssigned * 100, 2) : 0;

                return new Dictionary<string, string?>
                {
                    { "Subject", subjectName },
                    { "StudentCount", studentCount.ToString() },
                    { "HomeworkCount", hwList.Count.ToString() },
                    { "AssignedTeacher", teachers.Any() ? string.Join(", ", teachers) : "—" },
                    { "AverageSubmissionRate", $"{avgRate}%" },
                    { "CompletionRate", $"{completionRate}%" }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildTeacherwiseHomeworkReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Teacher", Label = "Teacher" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "HomeworkAssigned", Label = "Homework Assigned" },
            new() { Id = "TotalStudents", Label = "Total Students" },
            new() { Id = "SubmissionRate", Label = "Submission Rate" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!homeworks.Any()) { payload.TotalCount = 0; return payload; }

        var schedules = await LoadLearningPreviewScheduleKeysAsync(request.Filters, false);
        var studentCountMap = await ReadLearningScheduleStudentCountsAsync(schedules);

        // Expand: one row per (creatorId, subjectId, standardId, divisionId)
        var expanded = homeworks
            .SelectMany(hw => GetHomeworkSchedules(hw)
                .Select(s => (hw, divId: s.DivisionId, dueDate: s.DueDate)))
            .ToList();

        var rows = expanded
            .GroupBy(x => (x.hw.CreatorId, x.hw.SubjectId, x.hw.StandardId, x.divId))
            .OrderBy(g => g.Key.CreatorId.HasValue ? teacherByUserId.GetValueOrDefault(g.Key.CreatorId.Value, "") : "")
            .Select(g =>
            {
                var teacherName = g.Key.CreatorId.HasValue
                    ? teacherByUserId.GetValueOrDefault(g.Key.CreatorId.Value, "—") : "—";
                var subjectName = subjects.GetValueOrDefault(g.Key.SubjectId, "—");
                var className = standards.GetValueOrDefault(g.Key.StandardId, "—");
                var divName = divisions.GetValueOrDefault(g.Key.Item4, "—");
                var hwIds = g.Select(x => x.hw.Id).Distinct().ToHashSet();
                var eligible = hwIds.Select(id => studentCountMap.GetValueOrDefault((id, g.Key.Item4), 0)).ToList();
                var total = eligible.DefaultIfEmpty().Max();
                var subs = submissions.Where(s =>
                    s.HomeworkAssignmentId.HasValue && hwIds.Contains(s.HomeworkAssignmentId.Value)
                    && s.DivisionId == g.Key.Item4).ToList();
                var submitted = subs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.Late or SubmissionStatus.Reviewed
                    or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                var rate = eligible.Sum() > 0 ? Math.Round((double)submitted / eligible.Sum() * 100, 2) : 0;

                return new Dictionary<string, string?>
                {
                    { "Teacher", teacherName },
                    { "Subject", subjectName },
                    { "Class", className },
                    { "Division", divName },
                    { "HomeworkAssigned", hwIds.Count.ToString() },
                    { "TotalStudents", total.ToString() },
                    { "SubmissionRate", $"{rate}%" }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildStudentwiseHomeworkSummaryReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "StudentName", Label = "Student Name" },
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "AssignedHomework", Label = "Assigned Homework" },
            new() { Id = "Submitted", Label = "Submitted" },
            new() { Id = "Pending", Label = "Pending" },
            new() { Id = "Overdue", Label = "Overdue" },
            new() { Id = "CompletionPercent", Label = "Completion %" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!submissions.Any()) { payload.TotalCount = 0; return payload; }

        var hwSubjectMap = homeworks.ToDictionary(h => h.Id, h => h.SubjectId);
        var hwStandardMap = homeworks.ToDictionary(h => h.Id, h => h.StandardId);
        var today = DateTime.UtcNow.Date;

        var studentIds = submissions.Select(s => s.StudentId).Distinct().ToList();
        var studentQ = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQ.Where(s => studentIds.Contains(s.Id)));
        var studentMap = studentList.ToDictionary(s => s.Id);

        var rows = submissions
            .Where(s => s.HomeworkAssignmentId.HasValue && hwSubjectMap.ContainsKey(s.HomeworkAssignmentId.Value))
            .GroupBy(s => (s.StudentId, s.HomeworkAssignmentId!.Value == Guid.Empty ? Guid.Empty
                : hwSubjectMap[s.HomeworkAssignmentId.Value]))
            .OrderBy(g => studentMap.ContainsKey(g.Key.StudentId)
                ? BuildStudentName(studentMap[g.Key.StudentId]) : "")
            .Select(g =>
            {
                if (!studentMap.TryGetValue(g.Key.StudentId, out var student)) return null;
                var subjectName = subjects.GetValueOrDefault(g.Key.Item2, "—");
                var divName = divisions.GetValueOrDefault(g.First().DivisionId, "—");
                var hwSample = homeworks.FirstOrDefault(h => h.Id == g.First().HomeworkAssignmentId!.Value);
                var className = hwSample is not null ? standards.GetValueOrDefault(hwSample.StandardId, "—") : "—";

                var total = g.Count();
                var submitted = g.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.Late or SubmissionStatus.Reviewed
                    or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                var pending = g.Count(s => (s.Status is SubmissionStatus.NotSubmitted or SubmissionStatus.Draft)
                    && s.DueDate.Date >= today);
                var overdue = g.Count(s => (s.Status is SubmissionStatus.NotSubmitted or SubmissionStatus.Draft)
                    && s.DueDate.Date < today);
                var completionPct = total > 0 ? Math.Round((double)submitted / total * 100, 2) : 0;

                return new Dictionary<string, string?>
                {
                    { "StudentName", BuildStudentName(student) },
                    { "Class", className },
                    { "Division", divName },
                    { "Subject", subjectName },
                    { "AssignedHomework", total.ToString() },
                    { "Submitted", submitted.ToString() },
                    { "Pending", pending.ToString() },
                    { "Overdue", overdue.ToString() },
                    { "CompletionPercent", $"{completionPct}%" }
                };
            })
            .Where(r => r is not null).Select(r => r!).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildHomeworkCompletionStatusReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "HomeworkTitle", Label = "Homework Title" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "AssignedStudents", Label = "Assigned Students" },
            new() { Id = "Submitted", Label = "Submitted" },
            new() { Id = "Pending", Label = "Pending" },
            new() { Id = "CompletionPercent", Label = "Completion %" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!homeworks.Any()) { payload.TotalCount = 0; return payload; }

        var submissionsByHw = submissions
            .GroupBy(s => s.HomeworkAssignmentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var scheduleCounts = await ReadLearningScheduleStudentCountsAsync(await LoadLearningPreviewScheduleKeysAsync(request.Filters, false));
        var totals = scheduleCounts.GroupBy(pair => pair.Key.TaskId).ToDictionary(g => g.Key, g => g.Sum(pair => pair.Value));

        var rows = homeworks
            .OrderBy(h => h.CreationTime)
            .Select(hw =>
            {
                var subjectName = subjects.GetValueOrDefault(hw.SubjectId, "—");
                var hwSubs = submissionsByHw.GetValueOrDefault(hw.Id, new());
                var assignedStudents = totals.GetValueOrDefault(hw.Id);
                var submitted = hwSubs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.Late or SubmissionStatus.Reviewed
                    or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                var pending = assignedStudents - submitted;
                var completionPct = assignedStudents > 0
                    ? Math.Round((double)submitted / assignedStudents * 100, 2) : 0;

                return new Dictionary<string, string?>
                {
                    { "HomeworkTitle", hw.Title },
                    { "Subject", subjectName },
                    { "AssignedStudents", assignedStudents.ToString() },
                    { "Submitted", submitted.ToString() },
                    { "Pending", pending < 0 ? "0" : pending.ToString() },
                    { "CompletionPercent", $"{completionPct}%" }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildPendingHomeworkReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Student", Label = "Student" },
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Homework", Label = "Homework" },
            new() { Id = "DueDate", Label = "Due Date" },
            new() { Id = "DaysPending", Label = "Days Pending" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!submissions.Any()) { payload.TotalCount = 0; return payload; }

        var hwMap = homeworks.ToDictionary(h => h.Id);
        var today = DateTime.UtcNow.Date;

        var studentIds = submissions.Select(s => s.StudentId).Distinct().ToList();
        var studentQ = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQ.Where(s => studentIds.Contains(s.Id)));
        var studentMap = studentList.ToDictionary(s => s.Id);

        var rows = submissions
            .Where(s => s.Status is SubmissionStatus.NotSubmitted or SubmissionStatus.Draft
                        && s.HomeworkAssignmentId.HasValue && hwMap.ContainsKey(s.HomeworkAssignmentId.Value)
                        && studentMap.ContainsKey(s.StudentId))
            .OrderBy(s => s.DueDate)
            .Select(s =>
            {
                var hw = hwMap[s.HomeworkAssignmentId!.Value];
                var student = studentMap[s.StudentId];
                var className = standards.GetValueOrDefault(hw.StandardId, "—");
                var divName = divisions.GetValueOrDefault(s.DivisionId, "—");
                var subjectName = subjects.GetValueOrDefault(hw.SubjectId, "—");
                var daysPending = Math.Max(0, (today - s.DueDate.Date).Days);

                return new Dictionary<string, string?>
                {
                    { "Student", BuildStudentName(student) },
                    { "Class", className },
                    { "Division", divName },
                    { "Subject", subjectName },
                    { "Homework", hw.Title },
                    { "DueDate", s.DueDate.ToString("yyyy-MM-dd") },
                    { "DaysPending", daysPending.ToString() }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildOverdueHomeworkReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Student", Label = "Student" },
            new() { Id = "Homework", Label = "Homework" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "DueDate", Label = "Due Date" },
            new() { Id = "OverdueDays", Label = "Overdue Days" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!submissions.Any()) { payload.TotalCount = 0; return payload; }

        var hwMap = homeworks.ToDictionary(h => h.Id);
        var today = DateTime.UtcNow.Date;

        var studentIds = submissions.Select(s => s.StudentId).Distinct().ToList();
        var studentQ = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQ.Where(s => studentIds.Contains(s.Id)));
        var studentMap = studentList.ToDictionary(s => s.Id);

        var rows = submissions
            .Where(s => s.Status is SubmissionStatus.NotSubmitted or SubmissionStatus.Draft
                        && s.DueDate.Date < today
                        && s.HomeworkAssignmentId.HasValue && hwMap.ContainsKey(s.HomeworkAssignmentId.Value)
                        && studentMap.ContainsKey(s.StudentId))
            .OrderByDescending(s => (today - s.DueDate.Date).Days)
            .Select(s =>
            {
                var hw = hwMap[s.HomeworkAssignmentId!.Value];
                var student = studentMap[s.StudentId];
                var subjectName = subjects.GetValueOrDefault(hw.SubjectId, "—");
                var overdueDays = (today - s.DueDate.Date).Days;

                return new Dictionary<string, string?>
                {
                    { "Student", BuildStudentName(student) },
                    { "Homework", hw.Title },
                    { "Subject", subjectName },
                    { "DueDate", s.DueDate.ToString("yyyy-MM-dd") },
                    { "OverdueDays", overdueDays.ToString() }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildHomeworkSubmissionHistoryReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "SubmissionDate", Label = "Submission Date" },
            new() { Id = "Student", Label = "Student" },
            new() { Id = "Homework", Label = "Homework" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "SubmittedOnTime", Label = "Submitted On Time" },
            new() { Id = "SubmissionStatus", Label = "Submission Status" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!submissions.Any()) { payload.TotalCount = 0; return payload; }

        var hwMap = homeworks.ToDictionary(h => h.Id);

        var studentIds = submissions.Select(s => s.StudentId).Distinct().ToList();
        var studentQ = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQ.Where(s => studentIds.Contains(s.Id)));
        var studentMap = studentList.ToDictionary(s => s.Id);

        var rows = submissions
            .Where(s => s.HomeworkAssignmentId.HasValue && hwMap.ContainsKey(s.HomeworkAssignmentId.Value)
                        && studentMap.ContainsKey(s.StudentId))
            .OrderByDescending(s => s.SubmissionDate ?? DateTimeOffset.MinValue)
            .Select(s =>
            {
                var hw = hwMap[s.HomeworkAssignmentId!.Value];
                var student = studentMap[s.StudentId];
                var subjectName = subjects.GetValueOrDefault(hw.SubjectId, "—");
                var submittedOnTime = s.SubmissionDate.HasValue
                    ? (s.SubmissionDate.Value.UtcDateTime.Date <= s.DueDate.Date ? "Yes" : "No")
                    : "—";

                return new Dictionary<string, string?>
                {
                    { "SubmissionDate", s.SubmissionDate.HasValue
                        ? s.SubmissionDate.Value.ToString("yyyy-MM-dd") : "—" },
                    { "Student", BuildStudentName(student) },
                    { "Homework", hw.Title },
                    { "Subject", subjectName },
                    { "SubmittedOnTime", submittedOnTime },
                    { "SubmissionStatus", s.Status.ToString() }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildHomeworkWithAttachmentsReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "HomeworkTitle", Label = "Homework Title" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Teacher", Label = "Teacher" },
            new() { Id = "AttachmentCount", Label = "Attachment Count" },
            new() { Id = "AttachmentType", Label = "Attachment Type" },
            new() { Id = "AssignedDate", Label = "Assigned Date" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, _) =
            await LoadHomeworkContextAsync(request.Filters);

        // Only homework with attachments (AttachmentsJson or legacy DocumentUrl)
        var withAttachments = homeworks
            .Where(h => !string.IsNullOrWhiteSpace(h.AttachmentsJson) || !string.IsNullOrWhiteSpace(h.DocumentUrl))
            .OrderBy(h => h.CreationTime)
            .ToList();

        if (!withAttachments.Any()) { payload.TotalCount = 0; return payload; }

        var rows = withAttachments.Select(hw =>
        {
            var subjectName = subjects.GetValueOrDefault(hw.SubjectId, "—");
            var teacher = hw.CreatorId.HasValue
                ? teacherByUserId.GetValueOrDefault(hw.CreatorId.Value, "—") : "—";
            int count;
            if (!string.IsNullOrWhiteSpace(hw.AttachmentsJson))
            {
                try
                {
                    var arr = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement[]>(hw.AttachmentsJson);
                    count = arr?.Length ?? 1;
                }
                catch { count = 1; }
            }
            else
            {
                count = 1; // legacy DocumentUrl = 1 attachment
            }

            return new Dictionary<string, string?>
            {
                { "HomeworkTitle", hw.Title },
                { "Subject", subjectName },
                { "Teacher", teacher },
                { "AttachmentCount", count.ToString() },
                { "AttachmentType", "—" },  // type not stored in model
                { "AssignedDate", hw.CreationTime.ToString("yyyy-MM-dd") }
            };
        }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildHomeworkAcknowledgementReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        // Acknowledgement tracking not in data model; columns shown but acknowledgement fields are "—"
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Homework", Label = "Homework" },
            new() { Id = "Student", Label = "Student" },
            new() { Id = "AcknowledgedBy", Label = "Acknowledged By" },
            new() { Id = "AcknowledgementDate", Label = "Acknowledgement Date" },
            new() { Id = "Status", Label = "Status" }
        };

        var (homeworks, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadHomeworkContextAsync(request.Filters);

        if (!submissions.Any()) { payload.TotalCount = 0; return payload; }

        var hwMap = homeworks.ToDictionary(h => h.Id);
        var studentIds = submissions.Select(s => s.StudentId).Distinct().ToList();
        var studentQ = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQ.Where(s => studentIds.Contains(s.Id)));
        var studentMap = studentList.ToDictionary(s => s.Id);

        var rows = submissions
            .Where(s => s.HomeworkAssignmentId.HasValue && hwMap.ContainsKey(s.HomeworkAssignmentId.Value)
                        && studentMap.ContainsKey(s.StudentId))
            .OrderBy(s => s.HomeworkAssignmentId)
            .ThenBy(s => BuildStudentName(studentMap[s.StudentId]))
            .Select(s => new Dictionary<string, string?>
            {
                { "Homework", hwMap[s.HomeworkAssignmentId!.Value].Title },
                { "Student", BuildStudentName(studentMap[s.StudentId]) },
                { "AcknowledgedBy", "—" },
                { "AcknowledgementDate", "—" },
                { "Status", "—" }
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    // ─── Assignment reports ───────────────────────────────────────────────────
}
