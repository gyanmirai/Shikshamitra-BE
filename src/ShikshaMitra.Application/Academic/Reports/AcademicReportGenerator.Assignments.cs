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
    private static IEnumerable<(Guid DivisionId, DateTime DueDate)> GetAssignmentSchedules(AssignmentEntity a)
    {
        if (a.DivisionSchedules.Any())
            return a.DivisionSchedules.Select(ds => (ds.DivisionId, ds.DueDate));
        return new[] { (a.DivisionId, DateTime.MaxValue) };
    }

    private async Task<(
        List<AssignmentEntity> Assignments,
        Dictionary<Guid, string> Subjects,
        Dictionary<Guid, string> Standards,
        Dictionary<Guid, string> Divisions,
        Dictionary<Guid, string> TeacherByUserId,
        List<StudentSubmissionEntity> Submissions)> LoadAssignmentContextAsync(AcademicReportFilterDto filters)
    {
        var aQuery = await assignmentRepository.WithDetailsAsync(a => a.DivisionSchedules);

        if (filters.FromDate.HasValue)
            aQuery = aQuery.Where(a => a.CreationTime >= filters.FromDate.Value);
        if (filters.ToDate.HasValue)
            aQuery = aQuery.Where(a => a.CreationTime < filters.ToDate.Value.AddDays(1));
        if (filters.ClassIds?.Any() == true)
            aQuery = aQuery.Where(a => filters.ClassIds.Contains(a.StandardId));
        if (filters.SubjectIds?.Any() == true)
            aQuery = aQuery.Where(a => filters.SubjectIds.Contains(a.SubjectId));
        if (filters.AssignmentIds?.Any() == true)
            aQuery = aQuery.Where(a => filters.AssignmentIds.Contains(a.Id));

        if (filters.TeacherIds?.Any() == true)
        {
            var empQ = await employeeRepository.GetQueryableAsync();
            var teacherUserIds = await asyncExecuter.ToListAsync(
                empQ.Where(e => filters.TeacherIds.Contains(e.Id) && e.UserId != null)
                    .Select(e => e.UserId!.Value));
            aQuery = teacherUserIds.Any()
                ? aQuery.Where(a => a.CreatorId.HasValue && teacherUserIds.Contains(a.CreatorId.Value))
                : aQuery.Where(a => false);
        }

        var assignments = await asyncExecuter.ToListAsync(aQuery);

        if (filters.DivisionIds?.Any() == true)
        {
            assignments = assignments
                .Where(a => filters.DivisionIds.Contains(a.DivisionId)
                         || a.DivisionSchedules.Any(ds => filters.DivisionIds.Contains(ds.DivisionId)))
                .ToList();
        }

        var subjects = (await subjectRepository.GetListAsync()).ToDictionary(s => s.Id, s => s.Name);
        var standards = (await standardRepository.GetListAsync()).ToDictionary(s => s.Id, s => s.Name);
        var divisions = (await divisionRepository.GetListAsync()).ToDictionary(d => d.Id, d => d.Name);

        var empQuery = await employeeRepository.GetQueryableAsync();
        var employees = await asyncExecuter.ToListAsync(empQuery.Where(e => e.UserId != null));
        var teacherByUserId = employees.ToDictionary(e => e.UserId!.Value, e => e.EmployeeName);

        var aIds = assignments.Select(a => a.Id).ToList();
        List<StudentSubmissionEntity> submissions = [];
        if (aIds.Any())
        {
            var subQ = await GetEligibleLearningSubmissionsAsync(filters, assignments: true);
            subQ = subQ.Where(s => s.AssignmentId.HasValue && aIds.Contains(s.AssignmentId.Value));
            if (filters.DivisionIds?.Any() == true)
                subQ = subQ.Where(s => filters.DivisionIds.Contains(s.DivisionId));
            if (filters.StudentIds?.Any() == true)
                subQ = subQ.Where(s => filters.StudentIds.Contains(s.StudentId));
            submissions = await asyncExecuter.ToListAsync(subQ);
        }

        return (assignments, subjects, standards, divisions, teacherByUserId, submissions);
    }

    private async Task<AcademicReportPreviewDto> BuildAssignmentIssuanceReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "AssignmentTitle", Label = "Assignment Title" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Division", Label = "Division" },
            new() { Id = "AssignedBy", Label = "Assigned By" },
            new() { Id = "AssignedDate", Label = "Assigned Date" },
            new() { Id = "DueDate", Label = "Due Date" },
            new() { Id = "TotalStudents", Label = "Total Students" },
            new() { Id = "Status", Label = "Status" }
        };

        var (assignments, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadAssignmentContextAsync(request.Filters);

        if (!assignments.Any()) { payload.TotalCount = 0; return payload; }

        var schedules = await LoadLearningPreviewScheduleKeysAsync(request.Filters, true);
        var studentCountMap = await ReadLearningScheduleStudentCountsAsync(schedules);

        var rows = new List<Dictionary<string, string?>>();
        foreach (var a in assignments.OrderBy(a => a.CreationTime))
        {
            var subjectName = subjects.GetValueOrDefault(a.SubjectId, "—");
            var className = standards.GetValueOrDefault(a.StandardId, "—");
            var assignedBy = a.CreatorId.HasValue ? teacherByUserId.GetValueOrDefault(a.CreatorId.Value, "—") : "—";

            foreach (var (divId, dueDate) in GetAssignmentSchedules(a))
            {
                var divName = divisions.GetValueOrDefault(divId, "—");
                var totalStudents = studentCountMap.GetValueOrDefault((a.Id, divId), 0);
                rows.Add(new Dictionary<string, string?>
                {
                    { "AssignmentTitle", a.Title },
                    { "Subject", subjectName },
                    { "Class", className },
                    { "Division", divName },
                    { "AssignedBy", assignedBy },
                    { "AssignedDate", a.CreationTime.ToString("yyyy-MM-dd") },
                    { "DueDate", dueDate == DateTime.MaxValue ? "—" : dueDate.ToString("yyyy-MM-dd") },
                    { "TotalStudents", totalStudents.ToString() },
                    { "Status", a.Status.ToString() }
                });
            }
        }

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildAssignmentSubmissionReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Assignment", Label = "Assignment" },
            new() { Id = "Student", Label = "Student" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "SubmissionDate", Label = "Submission Date" },
            new() { Id = "SubmissionStatus", Label = "Submission Status" },
            new() { Id = "DueDate", Label = "Due Date" }
        };

        var (assignments, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadAssignmentContextAsync(request.Filters);

        if (!submissions.Any()) { payload.TotalCount = 0; return payload; }

        var aMap = assignments.ToDictionary(a => a.Id);
        var studentIds = submissions.Select(s => s.StudentId).Distinct().ToList();
        var studentQ = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQ.Where(s => studentIds.Contains(s.Id)));
        var studentMap = studentList.ToDictionary(s => s.Id);

        var rows = submissions
            .Where(s => s.AssignmentId.HasValue && aMap.ContainsKey(s.AssignmentId.Value)
                        && studentMap.ContainsKey(s.StudentId))
            .OrderBy(s => s.AssignmentId)
            .ThenBy(s => BuildStudentName(studentMap[s.StudentId]))
            .Select(s =>
            {
                var a = aMap[s.AssignmentId!.Value];
                var subjectName = subjects.GetValueOrDefault(a.SubjectId, "—");
                return new Dictionary<string, string?>
                {
                    { "Assignment", a.Title },
                    { "Student", BuildStudentName(studentMap[s.StudentId]) },
                    { "Subject", subjectName },
                    { "SubmissionDate", s.SubmissionDate.HasValue
                        ? s.SubmissionDate.Value.ToString("yyyy-MM-dd") : "—" },
                    { "SubmissionStatus", s.Status.ToString() },
                    { "DueDate", s.DueDate.ToString("yyyy-MM-dd") }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildAssignmentEvaluationReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Assignment", Label = "Assignment" },
            new() { Id = "EvaluatedBy", Label = "Evaluated By" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "EvaluationDate", Label = "Evaluation Date" },
            new() { Id = "StudentsEvaluated", Label = "Students Evaluated" },
            new() { Id = "PendingEvaluations", Label = "Pending Evaluations" },
            new() { Id = "Status", Label = "Status" }
        };

        var (assignments, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadAssignmentContextAsync(request.Filters);

        if (!assignments.Any()) { payload.TotalCount = 0; return payload; }

        var submissionsByAssignment = submissions
            .GroupBy(s => s.AssignmentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var rows = assignments
            .OrderBy(a => a.Title)
            .Select(a =>
            {
                var subjectName = subjects.GetValueOrDefault(a.SubjectId, "—");
                var subs = submissionsByAssignment.GetValueOrDefault(a.Id, new());
                var evaluated = subs.Where(s => s.Status == SubmissionStatus.Reviewed).ToList();
                var pendingEval = subs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.NeedsReview or SubmissionStatus.Late);

                var evaluators = evaluated
                    .Where(s => s.ReviewedBy.HasValue)
                    .Select(s => teacherByUserId.GetValueOrDefault(s.ReviewedBy!.Value, ""))
                    .Distinct()
                    .Where(n => !string.IsNullOrEmpty(n))
                    .ToList();

                var latestReview = evaluated
                    .Where(s => s.ReviewedAt.HasValue)
                    .Select(s => s.ReviewedAt!.Value)
                    .DefaultIfEmpty()
                    .Max();

                return new Dictionary<string, string?>
                {
                    { "Assignment", a.Title },
                    { "EvaluatedBy", evaluators.Any() ? string.Join(", ", evaluators) : "—" },
                    { "Subject", subjectName },
                    { "EvaluationDate", latestReview == default ? "—" : latestReview.ToString("yyyy-MM-dd") },
                    { "StudentsEvaluated", evaluated.Count.ToString() },
                    { "PendingEvaluations", pendingEval.ToString() },
                    { "Status", a.Status.ToString() }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildAssignmentMarksReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Student", Label = "Student" },
            new() { Id = "Assignment", Label = "Assignment" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "ObtainedMarks", Label = "Obtained Marks" },
            new() { Id = "TotalMarks", Label = "Total Marks" },
            new() { Id = "Percentage", Label = "Percentage" },
            new() { Id = "Grade", Label = "Grade" }
        };

        var (assignments, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadAssignmentContextAsync(request.Filters);

        if (!submissions.Any()) { payload.TotalCount = 0; return payload; }

        var aMap = assignments.ToDictionary(a => a.Id);
        var studentIds = submissions.Select(s => s.StudentId).Distinct().ToList();
        var studentQ = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQ.Where(s => studentIds.Contains(s.Id)));
        var studentMap = studentList.ToDictionary(s => s.Id);

        var rows = submissions
            .Where(s => s.AssignmentId.HasValue && aMap.ContainsKey(s.AssignmentId.Value)
                        && studentMap.ContainsKey(s.StudentId)
                        && s.Marks.HasValue)
            .OrderBy(s => BuildStudentName(studentMap[s.StudentId]))
            .ThenBy(s => s.AssignmentId)
            .Select(s =>
            {
                var a = aMap[s.AssignmentId!.Value];
                var subjectName = subjects.GetValueOrDefault(a.SubjectId, "—");
                var obtained = (double)(s.Marks ?? 0);
                var total = (double)(s.TotalMarks ?? a.TotalMarks);
                var pct = total > 0 ? Math.Round(obtained / total * 100, 2) : 0;
                var grade = ComputeGrade(obtained, total);
                return new Dictionary<string, string?>
                {
                    { "Student", BuildStudentName(studentMap[s.StudentId]) },
                    { "Assignment", a.Title },
                    { "Subject", subjectName },
                    { "ObtainedMarks", obtained.ToString("F2") },
                    { "TotalMarks", total.ToString("F0") },
                    { "Percentage", $"{pct}%" },
                    { "Grade", grade }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildLateSubmissionReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Student", Label = "Student" },
            new() { Id = "Assignment", Label = "Assignment" },
            new() { Id = "DueDate", Label = "Due Date" },
            new() { Id = "SubmissionDate", Label = "Submission Date" },
            new() { Id = "DelayDays", Label = "Delay Days" },
            new() { Id = "Subject", Label = "Subject" }
        };

        var (assignments, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadAssignmentContextAsync(request.Filters);

        if (!submissions.Any()) { payload.TotalCount = 0; return payload; }

        var aMap = assignments.ToDictionary(a => a.Id);
        var studentIds = submissions.Select(s => s.StudentId).Distinct().ToList();
        var studentQ = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQ.Where(s => studentIds.Contains(s.Id)));
        var studentMap = studentList.ToDictionary(s => s.Id);

        var rows = submissions
            .Where(s => s.Status == SubmissionStatus.Late
                        || (s.SubmissionDate.HasValue && s.SubmissionDate.Value.UtcDateTime.Date > s.DueDate.Date))
            .Where(s => s.AssignmentId.HasValue && aMap.ContainsKey(s.AssignmentId.Value)
                        && studentMap.ContainsKey(s.StudentId))
            .OrderByDescending(s => s.SubmissionDate.HasValue
                ? (s.SubmissionDate.Value.UtcDateTime.Date - s.DueDate.Date).Days : 0)
            .Select(s =>
            {
                var a = aMap[s.AssignmentId!.Value];
                var subjectName = subjects.GetValueOrDefault(a.SubjectId, "—");
                var delayDays = s.SubmissionDate.HasValue
                    ? Math.Max(0, (s.SubmissionDate.Value.UtcDateTime.Date - s.DueDate.Date).Days)
                    : 0;
                return new Dictionary<string, string?>
                {
                    { "Student", BuildStudentName(studentMap[s.StudentId]) },
                    { "Assignment", a.Title },
                    { "DueDate", s.DueDate.ToString("yyyy-MM-dd") },
                    { "SubmissionDate", s.SubmissionDate.HasValue
                        ? s.SubmissionDate.Value.ToString("yyyy-MM-dd") : "—" },
                    { "DelayDays", delayDays.ToString() },
                    { "Subject", subjectName }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildMissingAssignmentReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Student", Label = "Student" },
            new() { Id = "Assignment", Label = "Assignment" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "DueDate", Label = "Due Date" },
            new() { Id = "PendingDays", Label = "Pending Days" },
            new() { Id = "Teacher", Label = "Teacher" }
        };

        var (assignments, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadAssignmentContextAsync(request.Filters);

        if (!submissions.Any()) { payload.TotalCount = 0; return payload; }

        var aMap = assignments.ToDictionary(a => a.Id);
        var today = DateTime.UtcNow.Date;

        var studentIds = submissions.Select(s => s.StudentId).Distinct().ToList();
        var studentQ = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQ.Where(s => studentIds.Contains(s.Id)));
        var studentMap = studentList.ToDictionary(s => s.Id);

        var rows = submissions
            .Where(s => s.Status is SubmissionStatus.NotSubmitted or SubmissionStatus.Draft
                        && s.AssignmentId.HasValue && aMap.ContainsKey(s.AssignmentId.Value)
                        && studentMap.ContainsKey(s.StudentId))
            .OrderBy(s => s.DueDate)
            .Select(s =>
            {
                var a = aMap[s.AssignmentId!.Value];
                var subjectName = subjects.GetValueOrDefault(a.SubjectId, "—");
                var teacher = a.CreatorId.HasValue ? teacherByUserId.GetValueOrDefault(a.CreatorId.Value, "—") : "—";
                var pendingDays = Math.Max(0, (today - s.DueDate.Date).Days);
                return new Dictionary<string, string?>
                {
                    { "Student", BuildStudentName(studentMap[s.StudentId]) },
                    { "Assignment", a.Title },
                    { "Subject", subjectName },
                    { "DueDate", s.DueDate.ToString("yyyy-MM-dd") },
                    { "PendingDays", pendingDays.ToString() },
                    { "Teacher", teacher }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildAssignmentFeedbackReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Student", Label = "Student" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "Assignment", Label = "Assignment" },
            new() { Id = "Teacher", Label = "Teacher" },
            new() { Id = "FeedbackDate", Label = "Feedback Date" },
            new() { Id = "FeedbackRemarks", Label = "Feedback Remarks" },
            new() { Id = "Rating", Label = "Rating" }
        };

        var (assignments, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadAssignmentContextAsync(request.Filters);

        if (!submissions.Any()) { payload.TotalCount = 0; return payload; }

        var aMap = assignments.ToDictionary(a => a.Id);
        var studentIds = submissions.Select(s => s.StudentId).Distinct().ToList();
        var studentQ = await studentRepository.GetQueryableAsync();
        var studentList = await asyncExecuter.ToListAsync(studentQ.Where(s => studentIds.Contains(s.Id)));
        var studentMap = studentList.ToDictionary(s => s.Id);

        var rows = submissions
            .Where(s => (!string.IsNullOrWhiteSpace(s.Feedback) || !string.IsNullOrWhiteSpace(s.Remarks))
                        && s.AssignmentId.HasValue && aMap.ContainsKey(s.AssignmentId.Value)
                        && studentMap.ContainsKey(s.StudentId))
            .OrderBy(s => s.ReviewedAt ?? DateTimeOffset.MaxValue)
            .Select(s =>
            {
                var a = aMap[s.AssignmentId!.Value];
                var subjectName = subjects.GetValueOrDefault(a.SubjectId, "—");
                var teacher = s.ReviewedBy.HasValue ? teacherByUserId.GetValueOrDefault(s.ReviewedBy.Value, "—") : "—";
                var remarks = !string.IsNullOrWhiteSpace(s.Feedback) ? s.Feedback
                    : !string.IsNullOrWhiteSpace(s.Remarks) ? s.Remarks : "—";
                return new Dictionary<string, string?>
                {
                    { "Student", BuildStudentName(studentMap[s.StudentId]) },
                    { "Subject", subjectName },
                    { "Assignment", a.Title },
                    { "Teacher", teacher },
                    { "FeedbackDate", s.ReviewedAt.HasValue
                        ? s.ReviewedAt.Value.ToString("yyyy-MM-dd") : "—" },
                    { "FeedbackRemarks", remarks },
                    { "Rating", "—" }    // not in data model
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildAssignmentGradeDistributionReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Grade", Label = "Grade" },
            new() { Id = "Assignment", Label = "Assignment" },
            new() { Id = "StudentCount", Label = "Student Count" },
            new() { Id = "Percentage", Label = "Percentage" },
            new() { Id = "HighestMarks", Label = "Highest Marks" },
            new() { Id = "LowestMarks", Label = "Lowest Marks" }
        };

        var (assignments, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadAssignmentContextAsync(request.Filters);

        if (!assignments.Any()) { payload.TotalCount = 0; return payload; }

        var aMap = assignments.ToDictionary(a => a.Id);
        var gradeOrder = new[] { "A+", "A", "B+", "B", "C+", "C", "D", "F" };

        var gradedSubs = submissions
            .Where(s => s.Marks.HasValue && s.AssignmentId.HasValue && aMap.ContainsKey(s.AssignmentId.Value))
            .Select(s =>
            {
                var a = aMap[s.AssignmentId!.Value];
                var obtained = (double)(s.Marks ?? 0);
                var total = (double)(s.TotalMarks ?? a.TotalMarks);
                return (s.StudentId, AssignmentTitle: a.Title, AssignmentId: a.Id, obtained, total,
                    grade: ComputeGrade(obtained, total));
            })
            .ToList();

        var rows = new List<Dictionary<string, string?>>();
        foreach (var aGroup in gradedSubs.GroupBy(x => x.AssignmentId))
        {
            var assignmentTitle = aGroup.First().AssignmentTitle;
            var totalInAssignment = aGroup.Count();
            foreach (var grade in gradeOrder)
            {
                var gradeGroup = aGroup.Where(x => x.grade == grade).ToList();
                if (!gradeGroup.Any()) continue;
                var pct = totalInAssignment > 0
                    ? Math.Round((double)gradeGroup.Count / totalInAssignment * 100, 2) : 0;
                rows.Add(new Dictionary<string, string?>
                {
                    { "Grade", grade },
                    { "Assignment", assignmentTitle },
                    { "StudentCount", gradeGroup.Count.ToString() },
                    { "Percentage", $"{pct}%" },
                    { "HighestMarks", gradeGroup.Max(x => x.obtained).ToString("F2") },
                    { "LowestMarks", gradeGroup.Min(x => x.obtained).ToString("F2") }
                });
            }
        }

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    private async Task<AcademicReportPreviewDto> BuildAssignmentPerformanceReportAsync(
        AcademicReportRequestDto request,
        AcademicReportPreviewDto payload,
        bool exportAllRows)
    {
        payload.Columns = new List<AcademicReportColumnDto>
        {
            new() { Id = "Class", Label = "Class" },
            new() { Id = "Subject", Label = "Subject" },
            new() { Id = "TotalAssignments", Label = "Total Assignments" },
            new() { Id = "AverageScore", Label = "Average Score" },
            new() { Id = "HighestScore", Label = "Highest Score" },
            new() { Id = "LowestScore", Label = "Lowest Score" },
            new() { Id = "CompletionRate", Label = "Completion Rate" }
        };

        var (assignments, subjects, standards, divisions, teacherByUserId, submissions) =
            await LoadAssignmentContextAsync(request.Filters);

        if (!assignments.Any()) { payload.TotalCount = 0; return payload; }

        var aMap = assignments.ToDictionary(a => a.Id);
        var submissionsByAssignment = submissions
            .GroupBy(s => s.AssignmentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var scheduleCounts = await ReadLearningScheduleStudentCountsAsync(await LoadLearningPreviewScheduleKeysAsync(request.Filters, true));
        var totals = scheduleCounts.GroupBy(pair => pair.Key.TaskId).ToDictionary(g => g.Key, g => g.Sum(pair => pair.Value));

        var rows = assignments
            .GroupBy(a => (a.StandardId, a.SubjectId))
            .OrderBy(g => standards.GetValueOrDefault(g.Key.StandardId, ""))
            .ThenBy(g => subjects.GetValueOrDefault(g.Key.SubjectId, ""))
            .Select(g =>
            {
                var className = standards.GetValueOrDefault(g.Key.StandardId, "—");
                var subjectName = subjects.GetValueOrDefault(g.Key.SubjectId, "—");
                var aList = g.ToList();

                var gradedSubs = aList
                    .SelectMany(a => submissionsByAssignment.GetValueOrDefault(a.Id, new())
                        .Where(s => s.Marks.HasValue)
                        .Select(s => new
                        {
                            obtained = (double)(s.Marks ?? 0),
                            total = (double)(s.TotalMarks ?? a.TotalMarks)
                        }))
                    .ToList();

                var allSubs = aList
                    .SelectMany(a => submissionsByAssignment.GetValueOrDefault(a.Id, new()))
                    .ToList();
                var submitted = allSubs.Count(s => s.Status is SubmissionStatus.Submitted
                    or SubmissionStatus.Late or SubmissionStatus.Reviewed
                    or SubmissionStatus.Excused or SubmissionStatus.NeedsReview);
                var eligible = aList.Sum(task => totals.GetValueOrDefault(task.Id));
                var completionRate = eligible > 0
                    ? Math.Round((double)submitted / eligible * 100, 2) : 0;

                var avgScore = gradedSubs.Any()
                    ? Math.Round(gradedSubs.Average(x => x.total > 0 ? x.obtained / x.total * 100 : 0), 2) : 0;
                var highest = gradedSubs.Any() ? gradedSubs.Max(x => x.obtained) : 0;
                var lowest = gradedSubs.Any() ? gradedSubs.Min(x => x.obtained) : 0;

                return new Dictionary<string, string?>
                {
                    { "Class", className },
                    { "Subject", subjectName },
                    { "TotalAssignments", aList.Count.ToString() },
                    { "AverageScore", $"{avgScore}%" },
                    { "HighestScore", highest.ToString("F2") },
                    { "LowestScore", lowest.ToString("F2") },
                    { "CompletionRate", $"{completionRate}%" }
                };
            }).ToList();

        payload.TotalCount = rows.Count;
        payload.Page = request.Page;
        payload.PageSize = request.PageSize;
        payload.Rows = exportAllRows ? rows : rows.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return payload;
    }

    // ─── Analytics & Monitoring reports ──────────────────────────────────────
}
