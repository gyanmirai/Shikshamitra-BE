using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Mobile;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Academic.Examination.Exams;

/// <summary>Queries published exams for a placement verified by the owning entry point.</summary>
public sealed class PublishedStudentExamReader(IRepository<Exam, Guid> exams, IRepository<Subject, Guid> subjects,
	IRepository<ExamResultHeader, Guid> headers, IRepository<ExamResultDetail, Guid> details,
	IRepository<ExamMark, Guid> marks, ICurrentTenant tenant, IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task<List<Exam>> ReadExamsAsync(MobilePlacement placement, Guid? examId = null, string? search = null, Guid? subjectId = null)
	{
		var query = (await exams.WithDetailsAsync(x => x.ExamSubjects, x => x.ExamDivisions))
			.Where(x => x.TenantId == tenant.Id && x.StandardId == placement.StandardId &&
				(x.Status == ExamStatus.Published || x.Status == ExamStatus.Completed) &&
				x.ExamDivisions.Any(division => division.DivisionId == placement.DivisionId));
		if (examId.HasValue) query = query.Where(x => x.Id == examId.Value);
		if (subjectId.HasValue)
		{
			var yearStart = placement.Year.StartDate.Date;
			var yearEnd = placement.Year.EndDate.Date.AddDays(1);
			query = query.Where(x => x.ExamSubjects.Any(paper => paper.SubjectId == subjectId.Value &&
				paper.ExamDate >= yearStart && paper.ExamDate < yearEnd));
		}
		if (!string.IsNullOrWhiteSpace(search))
		{
			var term = search.Trim().ToLowerInvariant();
			query = query.Where(x => x.ExamName.ToLower().Contains(term));
		}
		return await queries.ToListAsync(query);
	}

	internal async Task<Dictionary<Guid, string>> ReadSubjectNamesAsync(IEnumerable<ExamSubject> papers)
	{
		var ids = papers.Select(paper => paper.SubjectId).Distinct().ToArray();
		if (ids.Length == 0) return [];
		return (await subjects.GetListAsync(x => x.TenantId == tenant.Id && Enumerable.Contains(ids, x.Id)))
			.ToDictionary(x => x.Id, x => x.Name);
	}

	internal async Task<Dictionary<Guid, PublishedStudentExamResult>> ReadResultsAsync(MobilePlacement placement, Guid[] examIds)
	{
		if (examIds.Length == 0) return [];
		var published = await headers.GetListAsync(x => x.TenantId == tenant.Id &&
			x.DivisionId == placement.DivisionId && Enumerable.Contains(examIds, x.ExamId) &&
			(x.Status == ExamResultStatus.Published || x.Status == ExamResultStatus.Frozen));
		if (published.Count == 0) return [];
		var headerIds = published.Select(x => x.Id).ToArray();
		var snapshots = await details.GetListAsync(x => x.TenantId == tenant.Id && x.StudentId == placement.Student.Id &&
			x.DivisionId == placement.DivisionId && Enumerable.Contains(examIds, x.ExamId) &&
			Enumerable.Contains(headerIds, x.ResultHeaderId));
		if (snapshots.Count == 0) return [];
		var resultExamIds = snapshots.Select(x => x.ExamId).Distinct().ToArray();
		var publishedMarks = await marks.GetListAsync(x => x.TenantId == tenant.Id && x.StudentId == placement.Student.Id &&
			x.DivisionId == placement.DivisionId && Enumerable.Contains(resultExamIds, x.ExamId) && x.IsPublished);
		var marksByExam = publishedMarks.ToLookup(x => x.ExamId);
		var snapshotsByHeader = snapshots.ToLookup(x => x.ResultHeaderId);
		return published.Select(header => new
			{
				header.ExamId,
				Detail = snapshotsByHeader[header.Id].SingleOrDefault(x => x.ExamId == header.ExamId)
			})
			.Where(x => x.Detail != null)
			.ToDictionary(x => x.ExamId, x => new PublishedStudentExamResult(x.Detail!, marksByExam[x.ExamId]));
	}

	internal static List<ExamSubject> ConsumerPapers(Exam exam, IReadOnlySet<Guid> assigned, DateTime? admissionDate,
		DateTime? yearStart = null, DateTime? yearEnd = null)
	{
		if (!admissionDate.HasValue) return [];
		return exam.ExamSubjects.Where(x => assigned.Contains(x.SubjectId) && x.ExamDate.HasValue &&
				x.ExamDate.Value.Date >= admissionDate.Value.Date &&
				(!yearStart.HasValue || x.ExamDate.Value.Date >= yearStart.Value.Date) &&
				(!yearEnd.HasValue || x.ExamDate.Value.Date <= yearEnd.Value.Date))
			.OrderBy(x => x.ExamDate).ThenBy(x => x.StartTime).ToList();
	}

	internal static string ScheduleStatus(Exam exam, ExamScheduleWindow window, DateTime utcNow) =>
		ExamScheduleStatusResolver.Resolve(exam.Status, window.StartAt, window.EndAt, utcNow) switch
		{
			ExamStatus.Completed => "completed",
			ExamStatus.Ongoing => "ongoing",
			_ => "upcoming"
		};
}

internal sealed class PublishedStudentExamResult(ExamResultDetail detail, IEnumerable<ExamMark> marks)
{
	private readonly ILookup<Guid, ExamMark> marksBySubject = marks.ToLookup(x => x.SubjectId);
	internal ExamResultDetail Detail { get; } = detail;
	internal bool IsWithheld => Detail.ResultStatus == ExamStudentResultStatus.Withheld;
	internal ExamMark? FindMark(Guid subjectId) => marksBySubject[subjectId].SingleOrDefault();
	internal bool HasCompleteMarks(IReadOnlyCollection<ExamSubject> papers) => papers.Count > 0 &&
		papers.All(paper => FindMark(paper.SubjectId) is { } mark && (mark.IsAbsent || mark.MarksObtained.HasValue));
}
