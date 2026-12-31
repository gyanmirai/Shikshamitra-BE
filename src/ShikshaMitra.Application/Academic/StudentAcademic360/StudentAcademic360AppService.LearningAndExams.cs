using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Registration;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Entities;
using StandardEntity = ShikshaMitra.TenantSettings.Standards.Standard;
using DivisionEntity = ShikshaMitra.TenantSettings.Divisions.Division;
using AcademicYearEntity = ShikshaMitra.TenantSettings.AcademicYears.AcademicYear;
using EducationMediumEntity = ShikshaMitra.TenantSettings.EducationMediums.EducationMedium;

namespace ShikshaMitra.Academic.StudentAcademic360;

public partial class StudentAcademic360AppService
{
    private async Task<StudentAcademic360LearningTaskSummaryDto> BuildLearningTasksAsync(
        Student student,
        StudentAcademic360Input input,
        Guid? academicYearId)
    {
        if (!student.StandardId.HasValue || !student.DivisionId.HasValue)
        {
            return new StudentAcademic360LearningTaskSummaryDto();
        }

        var divisionId = student.DivisionId.Value;
        var homeworkQuery = await homeworkRepository.GetQueryableAsync();
        var homeworks = await AsyncExecuter.ToListAsync(homeworkQuery.Where(h =>
            h.StandardId == student.StandardId.Value &&
            (!academicYearId.HasValue || h.AcademicYearId == academicYearId.Value) &&
            (h.Status == HomeworkStatus.Published || h.IsPublished || h.DivisionSchedules.Any(s => s.IsPublished)) &&
            ((h.DivisionId == divisionId && (h.IsPublished || h.Status == HomeworkStatus.Published)) ||
             h.DivisionSchedules.Any(s => s.DivisionId == divisionId && s.IsPublished)))
            .OrderBy(h => h.Id)
            .Select(h => new LearningTaskRead
            {
                Id = h.Id, Title = h.Title, SubjectId = h.SubjectId, CreationTime = h.CreationTime,
                AssignedDate = h.DivisionSchedules.Where(schedule => schedule.DivisionId == divisionId)
                    .Select(schedule => schedule.PublishedAt ?? schedule.PublishDate).FirstOrDefault() ?? h.CreationTime,
                DueDate = h.DivisionSchedules.Where(schedule => schedule.DivisionId == divisionId)
                    .Select(schedule => (DateTime?)schedule.DueDate).FirstOrDefault() ?? h.DueDate
            }));

        var assignmentQuery = await assignmentRepository.GetQueryableAsync();
        var assignments = await AsyncExecuter.ToListAsync(assignmentQuery.Where(a =>
            a.StandardId == student.StandardId.Value &&
            (!academicYearId.HasValue || a.AcademicYearId == academicYearId.Value) &&
            (a.Status == AssignmentStatus.Published || a.DivisionSchedules.Any(s => s.IsPublished)) &&
            a.DivisionSchedules.Any(s => s.DivisionId == divisionId && s.IsPublished))
            .OrderBy(a => a.Id)
            .Select(a => new LearningTaskRead
            {
                Id = a.Id, Title = a.Title, SubjectId = a.SubjectId, CreationTime = a.CreationTime, TotalMarks = a.TotalMarks,
                AssignedDate = a.DivisionSchedules.Where(schedule => schedule.DivisionId == divisionId && schedule.IsPublished)
                    .Select(schedule => schedule.PublishedAt ?? schedule.PublishDate).FirstOrDefault() ?? a.CreationTime,
                DueDate = a.DivisionSchedules.Where(schedule => schedule.DivisionId == divisionId && schedule.IsPublished)
                    .Select(schedule => (DateTime?)schedule.DueDate).FirstOrDefault()
            }));

        var homeworkIds = homeworks.Select(homework => homework.Id).ToList();
        var assignmentIds = assignments.Select(assignment => assignment.Id).ToList();
        var submissionQuery = await submissionRepository.GetQueryableAsync();
        var submissions = await AsyncExecuter.ToListAsync(submissionQuery.Where(submission => submission.StudentId == student.Id &&
                ((submission.HomeworkAssignmentId.HasValue && homeworkIds.Contains(submission.HomeworkAssignmentId.Value)) ||
                 (submission.AssignmentId.HasValue && assignmentIds.Contains(submission.AssignmentId.Value))))
            .Select(submission => new SubmissionRead
            {
                Id = submission.Id,
                HomeworkAssignmentId = submission.HomeworkAssignmentId, AssignmentId = submission.AssignmentId,
                Status = submission.Status, SubmissionDate = submission.SubmissionDate, CreationTime = submission.CreationTime,
                ReviewedAt = submission.ReviewedAt, GradedDate = submission.GradedDate,
                Marks = submission.Marks, TotalMarks = submission.TotalMarks
            }));
        var submissionByHomework = submissions.Where(submission => submission.HomeworkAssignmentId.HasValue)
            .GroupBy(submission => submission.HomeworkAssignmentId!.Value)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(submission => submission.SubmissionDate ?? DateTimeOffset.MinValue)
                .ThenByDescending(submission => submission.CreationTime).First());
        var submissionByAssignment = submissions.Where(submission => submission.AssignmentId.HasValue)
            .GroupBy(submission => submission.AssignmentId!.Value)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(submission => submission.SubmissionDate ?? DateTimeOffset.MinValue)
                .ThenByDescending(submission => submission.CreationTime).First());

        var subjectNames = await LoadSubjectNamesAsync(
            homeworks.Select(h => h.SubjectId).Concat(assignments.Select(a => a.SubjectId)));
        var tasks = new List<StudentAcademic360LearningTaskDto>();
        tasks.AddRange(homeworks.Select(homework =>
        {
            submissionByHomework.TryGetValue(homework.Id, out var submission);
            var status = submission?.Status ?? SubmissionStatus.NotSubmitted;
            return new StudentAcademic360LearningTaskDto
            {
                Id = homework.Id,
                Type = "Homework",
                Title = homework.Title,
                SubjectId = homework.SubjectId,
                SubjectName = subjectNames.GetValueOrDefault(homework.SubjectId, "Subject"),
                AssignedDate = homework.AssignedDate,
                DueDate = homework.DueDate ?? homework.CreationTime,
                Status = status.ToString(),
                SubmissionStatus = status.ToString(),
                EvaluationStatus = ResolveEvaluationStatus(submission),
                SubmissionDate = submission?.SubmissionDate?.DateTime,
                EvaluationDate = submission?.ReviewedAt?.DateTime ?? submission?.GradedDate?.DateTime,
                StatusCode = (int)status,
                Marks = submission?.Marks,
                TotalMarks = submission?.TotalMarks,
                Feedback = submission?.Feedback
            };
        }));

        tasks.AddRange(assignments.Select(assignment =>
        {
            submissionByAssignment.TryGetValue(assignment.Id, out var submission);
            var status = submission?.Status ?? SubmissionStatus.NotSubmitted;
            return new StudentAcademic360LearningTaskDto
            {
                Id = assignment.Id,
                Type = "Assignment",
                Title = assignment.Title,
                SubjectId = assignment.SubjectId,
                SubjectName = subjectNames.GetValueOrDefault(assignment.SubjectId, "Subject"),
                AssignedDate = assignment.AssignedDate,
                DueDate = assignment.DueDate ?? assignment.CreationTime,
                Status = status.ToString(),
                SubmissionStatus = status.ToString(),
                EvaluationStatus = ResolveEvaluationStatus(submission),
                SubmissionDate = submission?.SubmissionDate?.DateTime,
                EvaluationDate = submission?.ReviewedAt?.DateTime ?? submission?.GradedDate?.DateTime,
                StatusCode = (int)status,
                Marks = submission?.Marks,
                TotalMarks = submission?.TotalMarks ?? assignment.TotalMarks,
                Feedback = submission?.Feedback
            };
        }));

        var ordered = tasks.OrderByDescending(t => t.DueDate).ToList();
        var filtered = ordered.Where(task =>
            (string.IsNullOrEmpty(input.TaskStatusFilter) || input.TaskStatusFilter == "ALL" ||
             ResolveTaskFilterCategory(task) == input.TaskStatusFilter) &&
            (string.IsNullOrEmpty(input.TaskSubjectName) || input.TaskSubjectName == "ALL" ||
             task.SubjectName == input.TaskSubjectName)).ToList();
        var requestedTasks = input.TaskMaxResultCount <= 0
            ? filtered.Skip(input.TaskSkipCount).ToList()
            : filtered.Skip(input.TaskSkipCount).Take(input.TaskMaxResultCount).ToList();
        var recentTasks = ordered.Take(input.RecentTaskCount).ToList();
        var selectedTaskIds = requestedTasks.Concat(recentTasks).Select(task => task.Id).ToHashSet();
        var selectedSubmissions = submissionByHomework.Where(pair => selectedTaskIds.Contains(pair.Key)).Select(pair => pair.Value)
            .Concat(submissionByAssignment.Where(pair => selectedTaskIds.Contains(pair.Key)).Select(pair => pair.Value)).ToList();
        var selectedSubmissionIds = selectedSubmissions.Select(submission => submission.Id).ToArray();
        var feedback = await AsyncExecuter.ToListAsync(submissionQuery.Where(submission =>
            Enumerable.Contains(selectedSubmissionIds, submission.Id)).Select(submission => new { submission.Id, submission.Feedback }));
        var feedbackById = feedback.ToDictionary(row => row.Id, row => row.Feedback);
        foreach (var task in requestedTasks.Concat(recentTasks))
        {
            var submissionsByTask = task.Type == "Assignment" ? submissionByAssignment : submissionByHomework;
            if (submissionsByTask.TryGetValue(task.Id, out var submission)) task.Feedback = feedbackById.GetValueOrDefault(submission.Id);
        }

        return new StudentAcademic360LearningTaskSummaryDto
        {
            TotalAssigned = ordered.Count,
            FilteredTotalCount = filtered.Count,
            SubjectNames = ordered.Select(task => task.SubjectName).Distinct().ToList(),
            ResubmissionRequired = ordered.Count(task => ResolveTaskFilterCategory(task) == "RESUBMISSION_REQUIRED"),
            Submitted = ordered.Count(t => IsSubmitted((SubmissionStatus)t.StatusCode)),
            Pending = ordered.Count(t => t.StatusCode is (int)SubmissionStatus.NotSubmitted or (int)SubmissionStatus.Draft),
            Late = ordered.Count(t => t.StatusCode == (int)SubmissionStatus.Late),
            Reviewed = ordered.Count(t => t.StatusCode == (int)SubmissionStatus.Reviewed),
            PendingEvaluation = ordered.Count(t => t.StatusCode is (int)SubmissionStatus.Submitted or (int)SubmissionStatus.NeedsReview or (int)SubmissionStatus.Late),
            Tasks = requestedTasks,
            RecentTasks = recentTasks
        };
    }

    private async Task<List<StudentAcademic360ExamResultDto>> BuildExamResultsAsync(
        Student student,
        StudentAcademic360Input input,
        Guid? academicYearId,
        IReadOnlyCollection<Guid>? selectedExamIds = null)
    {
        if (!student.StandardId.HasValue || !student.DivisionId.HasValue)
        {
            return [];
        }

        var divisionId = student.DivisionId.Value;
        var examQuery = await examRepository.WithDetailsAsync(e => e.ExamSubjects, e => e.ExamDivisions);
        var publishedHeaders = (await resultHeaderRepository.GetQueryableAsync()).Where(header =>
            header.DivisionId == divisionId &&
            (header.Status == ExamResultStatus.Published || header.Status == ExamResultStatus.Frozen));
        var publishedMarks = (await examMarkRepository.GetQueryableAsync()).Where(mark =>
            mark.StudentId == student.Id && mark.DivisionId == divisionId && mark.IsPublished);
        var visibleQuery = examQuery
            .Where(e => e.StandardId == student.StandardId.Value
                && e.ExamDivisions.Any(d => d.DivisionId == divisionId)
                && (e.Status == ExamStatus.Published || e.Status == ExamStatus.Completed ||
                    publishedHeaders.Any(header => header.ExamId == e.Id) ||
                    publishedMarks.Any(mark => mark.ExamId == e.Id)));
        if (selectedExamIds != null) visibleQuery = visibleQuery.Where(exam => selectedExamIds.Contains(exam.Id));
        var visibleExams = visibleQuery.OrderByDescending(e => e.CreationTime).Skip(selectedExamIds == null ? input.ExamSkipCount : 0);

        if (selectedExamIds == null && input.ExamMaxResultCount > 0)
        {
            visibleExams = visibleExams.Take(input.ExamMaxResultCount);
        }

        var exams = await AsyncExecuter.ToListAsync(visibleExams);
        if (exams.Count == 0)
        {
            return [];
        }

        var examIds = exams.Select(e => e.Id).ToList();
        var subjectNames = await LoadSubjectNamesAsync(exams.SelectMany(e => e.ExamSubjects.Select(s => s.SubjectId)));
        var marks = await examMarkRepository.GetListAsync(m =>
            examIds.Contains(m.ExamId) &&
            m.StudentId == student.Id &&
            m.DivisionId == divisionId);
        var headers = await AsyncExecuter.ToListAsync(publishedHeaders.Where(header => examIds.Contains(header.ExamId)));
        var headerIds = headers.Select(h => h.Id).ToList();
        var details = headerIds.Count == 0
            ? []
            : await resultDetailRepository.GetListAsync(d =>
                headerIds.Contains(d.ResultHeaderId) &&
                d.StudentId == student.Id &&
                d.DivisionId == divisionId);

        var headersByExam = headers.ToLookup(header => header.ExamId);
        var detailsByHeader = details.ToLookup(detail => detail.ResultHeaderId);
        var marksByExam = marks.ToLookup(mark => mark.ExamId);
        return exams.Select(exam =>
        {
            var header = headersByExam[exam.Id].FirstOrDefault();
            var detail = header == null ? null : detailsByHeader[header.Id].FirstOrDefault(item => item.ExamId == exam.Id);
            var examMarks = marksByExam[exam.Id].Where(mark => detail != null || mark.IsPublished).ToList();
            var totalMarks = detail?.TotalMaxMarks ?? exam.ExamSubjects.Sum(s => s.TotalMarks ?? 0);
            var scoredMarks = examMarks.Where(mark => !mark.IsAbsent && mark.MarksObtained.HasValue).ToList();
            var obtained = detail?.TotalObtainedMarks ?? (scoredMarks.Count == 0 ? null : scoredMarks.Sum(mark => mark.MarksObtained));

            var examStart = exam.ExamSubjects.Where(s => s.StartTime.HasValue).Select(s => s.StartTime!.Value).OrderBy(x => x).FirstOrDefault();
            var examEnd = exam.ExamSubjects.Where(s => s.EndTime.HasValue).Select(s => s.EndTime!.Value).OrderByDescending(x => x).FirstOrDefault();
            var examDate = exam.ExamSubjects.Where(s => s.ExamDate.HasValue).Select(s => s.ExamDate!.Value).OrderBy(x => x).FirstOrDefault();
            var examStatus = ResolveExamStatus(exam.Status, examDate, examStart, examEnd);
            var gradingStatus = ResolveGradingStatus(examStatus, detail != null, header != null);

            return new StudentAcademic360ExamResultDto
            {
                ExamId = exam.Id,
                ExamName = exam.ExamName,
                ExamStatus = examStatus,
                GradingStatus = gradingStatus,
                ExamDate = examDate == default ? null : examDate,
                StartDate = examStart == default ? null : examStart,
                EndDate = examEnd == default ? null : examEnd,
                ResultAvailable = detail != null,
                ResultPublishedDate = detail != null ? header?.PublishedOn : null,
                ResultStatus = detail?.ResultStatus.ToString() ?? gradingStatus,
                Rank = detail?.ClassRank,
                TotalMarks = totalMarks,
                ObtainedMarks = obtained,
                Percentage = detail?.Percentage,
                Grade = detail?.Grade ?? string.Empty,
                Subjects = exam.ExamSubjects.Select(subject =>
                {
                    var mark = examMarks.FirstOrDefault(m => m.SubjectId == subject.SubjectId);
                    return new StudentSubjectMarkDto
                    {
                        SubjectName = subjectNames.GetValueOrDefault(subject.SubjectId, "Subject"),
                        MaxMarks = (subject.TotalMarks ?? 0).ToString("F2"),
                        MarksObtained = mark?.IsAbsent == true ? "Ab" : mark?.MarksObtained?.ToString("F2") ?? string.Empty,
                        Grade = string.Empty,
                        Remarks = mark?.Feedback ?? string.Empty,
                        IsPassed = mark is { IsAbsent: false, MarksObtained: double score } ? score >= (subject.PassingMarks ?? 0) : null
                    };
                }).ToList()
            };
        }).ToList();
    }

    private static string ResolveExamStatus(
        ExamStatus persistedStatus,
        DateTime? examDate,
        DateTime? startTime,
        DateTime? endTime)
    {
        if (persistedStatus == ExamStatus.Cancelled)
        {
            return "Cancelled";
        }

        if (persistedStatus == ExamStatus.Completed)
        {
            return "Completed";
        }

        if (!examDate.HasValue)
        {
            return persistedStatus == ExamStatus.Ongoing ? "Ongoing" : "Scheduled";
        }

        var start = examDate.Value.Date.Add(startTime?.TimeOfDay ?? TimeSpan.Zero);
        var end = examDate.Value.Date.Add(endTime?.TimeOfDay ?? TimeSpan.FromDays(1).Subtract(TimeSpan.FromTicks(1)));
        var now = DateTime.Now;
        if (now >= end)
        {
            return "Completed";
        }

        if (now >= start)
        {
            return "Ongoing";
        }

        return "Scheduled";
    }

    private static string ResolveGradingStatus(string examStatus, bool hasResult, bool hasPublishedHeader)
    {
        if (hasResult) return "Completed";
        if (hasPublishedHeader) return "No Result";
        return examStatus is "Scheduled" or "Ongoing" ? "Not Applicable" : "Not Started";
    }

    private static List<StudentAcademic360SubjectPerformanceDto> BuildSubjectPerformance(
        IReadOnlyCollection<StudentAcademic360ExamResultDto> exams)
    {
        return exams
            .SelectMany(e => e.Subjects.Select(subject => new
            {
                subject.SubjectName,
                Marks = double.TryParse(subject.MarksObtained, out var obtained) ? obtained : (double?)null,
                Max = double.TryParse(subject.MaxMarks, out var max) ? max : (double?)null,
                subject.Grade
            }))
            .Where(x => x.Marks.HasValue && x.Max.HasValue && x.Max.Value > 0)
            .GroupBy(x => x.SubjectName)
            .Select(group => new StudentAcademic360SubjectPerformanceDto
            {
                SubjectName = group.Key,
                ExamCount = group.Count(),
                AveragePercentage = Math.Round(group.Average(x => x.Marks!.Value * 100d / x.Max!.Value), 2),
                LatestGrade = group.FirstOrDefault()?.Grade ?? string.Empty
            })
            .OrderBy(x => x.SubjectName)
            .ToList();
    }
}
