using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.Academic.Dashboard;

public partial class AcademicDashboardAppService
{
    public async Task<TeacherAcademicDashboardAnalyticsDto> GetTeacherAnalyticsAsync()
    {
        var result = new TeacherAcademicDashboardAnalyticsDto();
        var assignments = await GetCurrentTeacherAssignmentsAsync();
        if (assignments.Count == 0)
        {
            return result;
        }

        var standardIds = assignments.Select(item => item.StandardId).Distinct().ToList();
        var divisions = await _divisionRepository.GetQueryableAsync();
        var divisionIds = divisions.Where(division => standardIds.Contains(division.StandardId)).Select(division => division.Id);
        var results = await _examResultDetailRepository.GetQueryableAsync();
        var distribution = await AsyncExecuter.FirstOrDefaultAsync(results.Where(item => divisionIds.Contains(item.DivisionId))
            .GroupBy(_ => 1)
            .Select(rows => new TeacherAcademicDashboardPerformanceDistributionDto
            {
                Excellent = rows.Count(item => item.Percentage >= 85),
                Good = rows.Count(item => item.Percentage >= 70 && item.Percentage < 85),
                Average = rows.Count(item => item.Percentage >= 50 && item.Percentage < 70),
                NeedsImprovement = rows.Count(item => item.Percentage < 50)
            }));
        result.PerformanceDistribution = distribution ?? new();

        var assignmentIds = assignments.Select(item => item.Id).ToList();
        var chapters = await _chapterRepository.GetQueryableAsync();
        var labels = await AsyncExecuter.ToListAsync(chapters.Where(chapter => assignmentIds.Contains(chapter.AssignedSubjectId))
            .Select(chapter => new { chapter.Id, chapter.ChapterNumber, chapter.ChapterName }));
        var chartChapters = labels.OrderBy(chapter => chapter.ChapterNumber).Take(6).ToList();
        if (chartChapters.Count == 0)
        {
            return result;
        }

        var chapterIds = chartChapters.Select(chapter => chapter.Id).ToList();
        var progressQuery = await _chapterProgressRepository.GetQueryableAsync();
        var progressRows = await AsyncExecuter.ToListAsync(progressQuery.Where(progress => chapterIds.Contains(progress.ChapterId))
            .GroupBy(progress => progress.ChapterId)
            .Select(rows => new { ChapterId = rows.Key, Progress = rows.Average(item => item.Progress) }));
        var progressByChapter = progressRows.ToDictionary(row => row.ChapterId, row => (int)Math.Round(row.Progress));
        result.ChapterProgressChart = new AcademicDashboardChapterCompletionChartDto
        {
            StandardNames = chartChapters.Select(chapter => chapter.ChapterName).ToList(),
            CompletionPercentages = chartChapters.Select(chapter =>
                progressByChapter.GetValueOrDefault(chapter.Id, 0)).ToList()
        };
        return result;
    }
}
