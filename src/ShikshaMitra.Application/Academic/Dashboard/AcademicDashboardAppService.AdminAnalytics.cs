using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;

namespace ShikshaMitra.Academic.Dashboard;

public partial class AcademicDashboardAppService
{
    public async Task<AdminAcademicDashboardAnalyticsDto> GetAdminAnalyticsAsync()
    {
        await EnsureAdminDashboardAccessAsync();

        var examQuery = await _examRepository.GetQueryableAsync();
        var exams = await AsyncExecuter.ToListAsync(examQuery
            .OrderByDescending(exam => exam.CreationTime).ThenBy(exam => exam.Id).Take(6).Select(exam =>
            new DashboardExamSummary(exam.Id, exam.ExamName, exam.Status, exam.CreationTime)));
        var examIds = exams.Select(exam => exam.Id).ToArray();
        var resultCounts = await GetDashboardResultCountsAsync(examIds: examIds);
        var groupedResults = resultCounts
            .GroupBy(result => result.ExamId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var subjectNames = new List<string>();
        var passCounts = new List<int>();
        var failCounts = new List<int>();

        foreach (var exam in exams)
        {
            subjectNames.Add(exam.ExamName);
            if (groupedResults.TryGetValue(exam.Id, out var examResults))
            {
                passCounts.Add(examResults
                    .Where(result => result.ResultStatus == ExamStudentResultStatus.Pass)
                    .Sum(result => result.Count));
                failCounts.Add(examResults
                    .Where(result => result.ResultStatus == ExamStudentResultStatus.Fail)
                    .Sum(result => result.Count));
            }
            else
            {
                passCounts.Add(0);
                failCounts.Add(0);
            }
        }

        var classProgressChart = await BuildClassProgressChartAsync();

        return new AdminAcademicDashboardAnalyticsDto
        {
            RecentActivities = exams
                .Take(2)
                .Select(exam => new AcademicDashboardActivityDto
                {
                    Id = exam.Id.ToString(),
                    Action = $"Exam '{exam.ExamName}' scheduled",
                    Actor = "Admin",
                    Time = "Recent",
                    Type = "schedule"
                })
                .ToList(),
            SubjectPassFailChart = new AcademicDashboardPassFailChartDto
            {
                SubjectNames = subjectNames,
                PassCounts = passCounts,
                FailCounts = failCounts
            },
            ClassSyllabusProgressChart = classProgressChart
        };
    }

    private async Task<AcademicDashboardClassProgressChartDto> BuildClassProgressChartAsync()
    {
        var divisions = await _divisionRepository.GetQueryableAsync();
        var standards = await _standardRepository.GetQueryableAsync();
        var divisionLabels = await AsyncExecuter.ToListAsync(
            from division in divisions
            join standard in standards on division.StandardId equals standard.Id into matches
            from standard in matches.DefaultIfEmpty()
            select new { division.Id, division.Name, StandardName = standard == null ? "Class" : standard.Name });
        var rows = divisionLabels
            .Select(division => new
            {
                division.Id,
                Label = $"{division.StandardName} - {division.Name}",
            })
            .OrderBy(row => row.Label)
            .ThenBy(row => row.Id)
            .Take(10)
            .ToList();
        var divisionIds = rows.Select(row => row.Id).ToArray();
        var progress = await GetTenantDashboardProgressQueryAsync();
        var averages = await AsyncExecuter.ToListAsync(progress
            .Where(item => Enumerable.Contains(divisionIds, item.DivisionId))
            .GroupBy(item => item.DivisionId)
            .Select(group => new { DivisionId = group.Key, Progress = group.Average(item => item.Progress) }));
        var progressByDivision = averages.ToDictionary(item => item.DivisionId, item => (int)Math.Round(item.Progress));

        return new AcademicDashboardClassProgressChartDto
        {
            ClassNames = rows.Select(row => row.Label).ToList(),
            CompletionPercentages = rows.Select(row => Math.Clamp(progressByDivision.GetValueOrDefault(row.Id), 0, 100)).ToList()
        };
    }
}
