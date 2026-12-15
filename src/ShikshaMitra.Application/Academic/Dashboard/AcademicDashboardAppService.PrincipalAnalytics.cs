using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Dashboard;

public partial class AcademicDashboardAppService
{
    public async Task<PrincipalAcademicDashboardAnalyticsDto> GetPrincipalAnalyticsAsync()
    {
        var standards = await _standardRepository.GetQueryableAsync();
        var stages = await LazyServiceProvider.LazyGetRequiredService<IRepository<EducationMediumStage, Guid>>().GetQueryableAsync();
        var mediums = await LazyServiceProvider.LazyGetRequiredService<IRepository<EducationMedium, Guid>>().GetQueryableAsync();
        var boards = await LazyServiceProvider.LazyGetRequiredService<IRepository<EducationBoard, Guid>>().GetQueryableAsync();
        var years = await LazyServiceProvider.LazyGetRequiredService<IRepository<AcademicYear, Guid>>().GetQueryableAsync();
        var standardLabels = await AsyncExecuter.ToListAsync(
            from standard in standards
            join stage in stages on standard.EducationMediumStageId equals stage.Id
            join medium in mediums on stage.EducationMediumId equals medium.Id
            join board in boards on medium.EducationBoardId equals board.Id
            join year in years on board.AcademicYearId equals year.Id
            orderby standard.Id
            select new { standard.Id, standard.Name });
        var chartStandards = standardLabels.OrderBy(item => item.Name).Take(6).ToList();
        var chartStandardIds = chartStandards.Select(item => item.Id).ToList();
        var divisions = await _divisionRepository.GetQueryableAsync();
        var progress = await GetTenantDashboardProgressQueryAsync();
        var classAverages = await AsyncExecuter.ToListAsync(
            from row in progress
            join division in divisions.Where(item => chartStandardIds.Contains(item.StandardId))
                on row.DivisionId equals division.Id
            group row by division.StandardId into rows
            select new { StandardId = rows.Key, Progress = rows.Average(item => item.Progress) });
        var averagesByStandard = classAverages.ToDictionary(item => item.StandardId, item => (int)Math.Round(item.Progress));

        var exams = await _examRepository.GetListAsync();
        var examResultCounts = await GetDashboardResultCountsAsync();
        var countsByExam = examResultCounts.GroupBy(item => item.ExamId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var subjectNames = new List<string>();
        var passCounts = new List<int>();
        var failCounts = new List<int>();
        foreach (var exam in exams.Take(6))
        {
            subjectNames.Add(exam.ExamName);
            countsByExam.TryGetValue(exam.Id, out var counts);
            passCounts.Add(counts?.Where(item => item.ResultStatus == ExamStudentResultStatus.Pass)
                .Sum(item => item.Count) ?? 0);
            failCounts.Add(counts?.Where(item => item.ResultStatus == ExamStudentResultStatus.Fail)
                .Sum(item => item.Count) ?? 0);
        }

        var resultQuery = await _examResultDetailRepository.GetQueryableAsync();
        var topResults = await AsyncExecuter.ToListAsync(resultQuery
            .OrderByDescending(item => item.Percentage).Take(3)
            .Select(item => new { item.Id, item.StudentId, item.Percentage }));
        var bottomResults = await AsyncExecuter.ToListAsync(resultQuery
            .OrderBy(item => item.Percentage).Take(3)
            .Select(item => new { item.Id, item.StudentId, item.Percentage }));
        var studentIds = topResults.Select(item => item.StudentId)
            .Concat(bottomResults.Select(item => item.StudentId)).Distinct().ToList();
        var studentNames = new Dictionary<Guid, string>();
        if (studentIds.Count > 0)
        {
            var students = await _studentRepository.GetQueryableAsync();
            var names = await AsyncExecuter.ToListAsync(students.Where(student => studentIds.Contains(student.Id))
                .Select(student => new { student.Id, student.FirstName, student.LastName }));
            studentNames = names.ToDictionary(student => student.Id, student => $"{student.FirstName} {student.LastName}".Trim());
        }

        return new PrincipalAcademicDashboardAnalyticsDto
        {
            ChapterCompletionChart = new AcademicDashboardChapterCompletionChartDto
            {
                StandardNames = chartStandards.Select(item => item.Name).ToList(),
                CompletionPercentages = chartStandards.Select(item => averagesByStandard.GetValueOrDefault(item.Id)).ToList()
            },
            SubjectPassFailChart = new AcademicDashboardPassFailChartDto
            {
                SubjectNames = subjectNames,
                PassCounts = passCounts,
                FailCounts = failCounts
            },
            TopPerformers = studentNames.Count == 0 ? [] : topResults.Select(item => new AcademicDashboardPerformerDto
            {
                Id = item.Id.ToString(), Name = studentNames.GetValueOrDefault(item.StudentId, string.Empty),
                AvatarUrl = string.Empty, TotalMarks = (int)item.Percentage
            }).ToList(),
            BottomPerformers = studentNames.Count == 0 ? [] : bottomResults.Select(item => new AcademicDashboardPerformerDto
            {
                Id = item.Id.ToString(), Name = studentNames.GetValueOrDefault(item.StudentId, string.Empty),
                AvatarUrl = string.Empty, TotalMarks = (int)item.Percentage
            }).ToList()
        };
    }
}
