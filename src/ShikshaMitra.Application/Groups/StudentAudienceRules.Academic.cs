using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Groups;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Application.Groups;

public partial class StudentAudienceRules
{
    private async Task<IQueryable<Student>> ApplyAcademicAsync(IQueryable<Student> students, Guid yearId,
        List<StudentRuleDto> rules)
    {
        var onboardingRules = rules.Where(rule => rule.Field == StudentRuleField.OnboardingStatus).ToList();
        if (onboardingRules.Count > 0)
        {
            if (!await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.OnboardingView))
                return students.Where(_ => false);
            var onboarding = LazyServiceProvider.LazyGetRequiredService<StudentOnboardingAppService>();
            var cases = (await onboarding.GetScopedCasesAsync()).Where(item => item.AcademicYearId == yearId);
            var ids = RuleQueryBuilder.ApplyStudentRules(cases, onboardingRules, _ => nameof(StudentOnboardingCase.Status))
                .Select(item => item.StudentId);
            students = students.Where(student => ids.Contains(student.Id));
        }

        var examRules = rules.Where(rule => ExamProperty(rule.Field).Length > 0).ToList();
        if (examRules.Count > 0)
        {
            if (!await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.ExamResultsView))
                return students.Where(_ => false);
            var results = await GetExamRulesQueryAsync(yearId);
            var ids = RuleQueryBuilder.ApplyStudentRules(results, examRules, ExamProperty).Select(item => item.StudentId);
            students = students.Where(student => ids.Contains(student.Id));
        }

        var submissionRules = rules.Where(rule => SubmissionProperty(rule.Field).Length > 0).ToList();
        if (submissionRules.Count > 0)
        {
            if (!await AuthorizationService.IsGrantedAsync(RuleFieldsAppService.LearningSubmissionsView))
                return students.Where(_ => false);
            var results = await GetSubmissionRulesQueryAsync(yearId);
            var ids = RuleQueryBuilder.ApplyStudentRules(results, submissionRules, SubmissionProperty)
                .Select(item => item.StudentId);
            students = students.Where(student => ids.Contains(student.Id));
        }

        return students;
    }

    internal async Task<IQueryable<string?>> GetAcademicValueQueryAsync(Guid yearId, StudentRuleField field)
    {
        if (field == StudentRuleField.LearningTaskTitle)
            return (await GetSubmissionRulesQueryAsync(yearId)).Select(item => item.Title);

        var results = await GetExamRulesQueryAsync(yearId);
        return field == StudentRuleField.PublishedExamGrade
            ? results.Select(item => item.Grade)
            : results.Select(item => item.Name);
    }

    private async Task<IQueryable<ExamRuleRow>> GetExamRulesQueryAsync(Guid yearId)
    {
        var exams = await QueryAsync<Exam>();
        var headers = await QueryAsync<ExamResultHeader>();
        var divisionIds = await GetScopedDivisionIdsAsync(yearId);
        return from item in await QueryAsync<ExamResultDetail>()
            join header in headers on item.ResultHeaderId equals header.Id
            join exam in exams on header.ExamId equals exam.Id
            where divisionIds.Contains(header.DivisionId) && item.DivisionId == header.DivisionId &&
                header.PublishedOn.HasValue && item.ResultStatus != ExamStudentResultStatus.Withheld
            select new ExamRuleRow
            {
                StudentId = item.StudentId, Name = exam.ExamName, Grade = item.Grade,
                Percentage = item.Percentage, Status = item.ResultStatus,
            };
    }

    private async Task<IQueryable<SubmissionRuleRow>> GetSubmissionRulesQueryAsync(Guid yearId)
    {
        var divisions = await GetScopedDivisionIdsAsync(yearId);
        var submissions = (await QueryAsync<StudentSubmissionEntity>()).Where(item => divisions.Contains(item.DivisionId));
        var homework = from item in submissions
            join task in await QueryAsync<HomeworkAssignmentEntity>() on item.HomeworkAssignmentId equals (Guid?)task.Id
            where (task.AcademicYearId == null || task.AcademicYearId == yearId) &&
                (task.Status == HomeworkStatus.Published || task.Status == HomeworkStatus.Closed)
            select new SubmissionRuleRow { StudentId = item.StudentId, Title = task.Title, Status = item.Status };
        var assignments = from item in submissions
            join task in await QueryAsync<AssignmentEntity>() on item.AssignmentId equals (Guid?)task.Id
            where (task.AcademicYearId == null || task.AcademicYearId == yearId) &&
                (task.Status == AssignmentStatus.Published || task.Status == AssignmentStatus.Closed)
            select new SubmissionRuleRow { StudentId = item.StudentId, Title = task.Title, Status = item.Status };
        return homework.Concat(assignments);
    }

    private async Task<IQueryable<Guid>> GetScopedDivisionIdsAsync(Guid yearId) =>
        (await studentScope.ApplyCurrentUserDivisionScopeAsync(await QueryAsync<Division>(), yearId)).Select(division => division.Id);

    private Task<IQueryable<T>> QueryAsync<T>() where T : class, IEntity<Guid> =>
        LazyServiceProvider.LazyGetRequiredService<IRepository<T, Guid>>().GetQueryableAsync();

    private static string ExamProperty(StudentRuleField field) => field switch
    {
        StudentRuleField.PublishedExamName => nameof(ExamRuleRow.Name),
        StudentRuleField.PublishedExamGrade => nameof(ExamRuleRow.Grade),
        StudentRuleField.PublishedExamPercentage => nameof(ExamRuleRow.Percentage),
        StudentRuleField.PublishedExamResult => nameof(ExamRuleRow.Status),
        _ => string.Empty,
    };

    private static string SubmissionProperty(StudentRuleField field) => field switch
    {
        StudentRuleField.LearningTaskTitle => nameof(SubmissionRuleRow.Title),
        StudentRuleField.LearningTaskSubmissionStatus => nameof(SubmissionRuleRow.Status),
        _ => string.Empty,
    };

    private sealed class ExamRuleRow
    {
        public Guid StudentId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Grade { get; init; } = string.Empty;
        public double Percentage { get; init; }
        public ExamStudentResultStatus Status { get; init; }
    }

    private sealed class SubmissionRuleRow
    {
        public Guid StudentId { get; init; }
        public string Title { get; init; } = string.Empty;
        public SubmissionStatus Status { get; init; }
    }
}
