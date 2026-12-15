using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Students.Records;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Timing;

namespace ShikshaMitra.Academic.Examination.Exams;

/// <summary>Projects published exam data for the staff-authorized student and year.</summary>
public sealed class StudentProfileExamReader(PublishedStudentExamReader source, StudentAcademicSubjectReader subjects,
	IClock clock) : ITransientDependency
{
	public async Task<(List<StudentProfileExamDto> Items, int TotalCount)> GetExamsAsync(MobilePlacement placement,
		int pageNumber, int pageSize, string? status, string? search, Guid? subjectId = null)
	{
		var matched = (await ReadSchedulesAsync(placement, search: search))
			.Where(x => (string.IsNullOrWhiteSpace(status) || status.Equals("all", StringComparison.OrdinalIgnoreCase) ||
				status.Equals(x.Status, StringComparison.OrdinalIgnoreCase)) &&
				(!subjectId.HasValue || x.Papers.Any(paper => paper.SubjectId == subjectId.Value))).ToList();
		var page = matched.Skip((int)Math.Min((long)(pageNumber - 1) * pageSize, int.MaxValue)).Take(pageSize).ToList();
		var results = await source.ReadResultsAsync(placement, page.Select(x => x.Id).ToArray());
		var names = await source.ReadSubjectNamesAsync(page.SelectMany(x => x.Papers));
		return (page.Select(row => MapExam(row, names, results.GetValueOrDefault(row.Id), false)).ToList(), matched.Count);
	}

	public async Task<StudentProfileExamDto> GetExamAsync(MobilePlacement placement, Guid examId, bool canViewResults)
	{
		var row = (await ReadSchedulesAsync(placement, examId)).SingleOrDefault() ??
			throw new EntityNotFoundException(typeof(Exam), examId);
		var results = await source.ReadResultsAsync(placement, [row.Id]);
		var names = await source.ReadSubjectNamesAsync(row.Papers);
		return MapExam(row, names, results.GetValueOrDefault(row.Id), canViewResults);
	}

	public async Task<List<StudentProfileSubjectPerformanceDto>> GetSubjectPerformanceAsync(MobilePlacement placement)
	{
		var schedules = await ReadSchedulesAsync(placement);
		var results = await source.ReadResultsAsync(placement, schedules.Select(x => x.Id).ToArray());
		var scores = schedules.Where(row => IsReleased(row, results.GetValueOrDefault(row.Id)))
			.SelectMany(row => row.Papers.DistinctBy(paper => paper.SubjectId)
				.Select(paper => (Paper: paper, Mark: results[row.Id].FindMark(paper.SubjectId))))
			.Where(x => x.Paper.TotalMarks is > 0 && x.Mark is { IsAbsent: false, MarksObtained: not null })
			.ToList();
		var names = await source.ReadSubjectNamesAsync(scores.Select(x => x.Paper));
		return scores.GroupBy(x => x.Paper.SubjectId)
			.Select(group => new StudentProfileSubjectPerformanceDto(group.Key, names.GetValueOrDefault(group.Key, "Subject"),
				group.Count(), Math.Round(group.Average(x => 100 * x.Mark!.MarksObtained!.Value / x.Paper.TotalMarks!.Value), 2)))
			.OrderBy(x => x.SubjectName).ThenBy(x => x.SubjectId).ToList();
	}

	private async Task<List<ExamSchedule>> ReadSchedulesAsync(MobilePlacement placement, Guid? examId = null, string? search = null)
	{
		if (!placement.AdmissionEffectiveDate.HasValue) return [];
		var assigned = (await subjects.GetSubjectsAsync(placement)).Select(x => x.SubjectId).ToHashSet();
		if (assigned.Count == 0) return [];
		var exams = await source.ReadExamsAsync(placement, examId, search);
		var utcNow = clock.Now;
		return exams.Select(exam =>
			{
				var papers = PublishedStudentExamReader.ConsumerPapers(exam, assigned, placement.AdmissionEffectiveDate,
					placement.Year.StartDate, placement.Year.EndDate);
				var window = ExamScheduleStatusResolver.GetWindow(exam.ExamSubjects
					.Where(paper => paper.ExamDate.HasValue && paper.ExamDate.Value.Date >= placement.Year.StartDate.Date &&
						paper.ExamDate.Value.Date <= placement.Year.EndDate.Date)
					.Select(paper => (paper.ExamDate, paper.StartTime, paper.EndTime)));
				return new ExamSchedule(exam.Id, exam.ExamName, PublishedStudentExamReader.ScheduleStatus(exam, window, utcNow), papers);
			})
			.Where(x => x.Papers.Count > 0).OrderBy(x => x.Papers[0].ExamDate).ThenBy(x => x.Id).ToList();
	}

	private static bool IsReleased(ExamSchedule row, PublishedStudentExamResult? result) =>
		result is { IsWithheld: false } && result.HasCompleteMarks(row.Papers);

	private static StudentProfileExamDto MapExam(ExamSchedule row, Dictionary<Guid, string> names,
		PublishedStudentExamResult? result, bool canViewResults)
	{
		var released = IsReleased(row, result);
		var visible = canViewResults && released;
		var status = released ? "published" : result is { IsWithheld: true } ? "unavailable" : "pending";
		var papers = row.Papers.Select(paper =>
		{
			var mark = visible ? result!.FindMark(paper.SubjectId) : null;
			return new StudentProfileExamPaperDto(paper.Id, paper.SubjectId, names.GetValueOrDefault(paper.SubjectId, "Subject"),
				DateOnly.FromDateTime(paper.ExamDate!.Value), paper.StartTime, paper.EndTime,
				visible ? paper.TotalMarks : null, mark is { IsAbsent: false } ? mark.MarksObtained : null, mark?.IsAbsent);
		}).ToList();
		var dto = new StudentProfileExamDto(row.Id, row.Title, row.Status, status, papers[0].ExamDate, papers);
		if (!visible || papers.Any(paper => paper.TotalMarks is not > 0)) return dto;

		// The stored result can include earlier or unassigned papers. Summarize only the papers in this view.
		var total = papers.Sum(paper => paper.TotalMarks!.Value);
		var obtained = papers.Sum(paper => paper.MarksObtained ?? 0);
		var snapshot = result!.Detail;
		var sameTotals = Math.Abs(snapshot.TotalMaxMarks - total) < 0.005 &&
			Math.Abs(snapshot.TotalObtainedMarks - obtained) < 0.005;
		return dto with { OverallTotal = total, OverallObtained = obtained, Percentage = Math.Round(100 * obtained / total, 2),
			Grade = sameTotals ? snapshot.Grade : null };
	}

	private sealed record ExamSchedule(Guid Id, string Title, string Status, List<ExamSubject> Papers);
}
