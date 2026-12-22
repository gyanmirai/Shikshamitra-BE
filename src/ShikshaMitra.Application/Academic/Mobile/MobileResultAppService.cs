using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Academic.Examination.Settings;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Mobile;

[Authorize]
[RemoteService(false)]
public class MobileResultAppService(MobileAcademicContextAppService context, MobileExamAppService exams,
	IRepository<ExamResultHeader, Guid> headers, IRepository<ExamResultDetail, Guid> details,
	IRepository<ExamMark, Guid> marks, IRepository<Exam, Guid> examRepository,
	IRepository<GradingScale, Guid> gradingScales) : ApplicationService, IMobileResultAppService
{
	public async Task<List<MobileYearDto>> GetYearsAsync(MobileAcademicInput input) =>
		(await context.GetAsync(new() { StudentId = input.StudentId, AcademicYearId = input.AcademicYearId })).AvailableAcademicYears;

	public async Task<MobilePage<MobileResultDto>> GetListAsync(MobileListInput input)
	{
		var p = await context.ResolveAsync(input);
		var examRows = await exams.ReadDtosAsync(p, input.SubjectId);
		if (examRows.Count == 0) return MobileAcademicContextAppService.Page(Array.Empty<MobileResultDto>(), input, p);
		var visibleExamIds = examRows.Select(exam => exam.Id).ToArray();
		var cards = (await AsyncExecuter.ToListAsync(await GetPublishedCardsQueryAsync(p, examIds: visibleExamIds)))
			.ToDictionary(card => card.HeaderId);
		var legacyRows = await ReadLegacyRowsAsync(p, examRows);
		var rows = legacyRows.Select(row => cards.TryGetValue(row.Id, out var publication)
			? ToPublishedResult(publication with { ExamDate = row.ExamDate }, ReportCardPilotBuilder.Read(publication.Json), p)
			: row);
		if (!string.IsNullOrWhiteSpace(input.Search)) rows = rows.Where(x => x.ExamTitle.Contains(input.Search.Trim(), StringComparison.OrdinalIgnoreCase));
		if (!string.IsNullOrEmpty(input.Status)) rows = rows.Where(x => x.Status == input.Status);
		if (input.SubjectId.HasValue) rows = rows.OrderByDescending(x => x.ExamDate).ThenBy(x => x.Id);
		var page = MobileAcademicContextAppService.Page(rows, input, p);
		if (input.SubjectId.HasValue)
			await PopulateSubjectResultsAsync(page.Items, examRows, cards, input.SubjectId.Value, p);
		return page;
	}

	private async Task PopulateSubjectResultsAsync(List<MobileResultDto> rows, IReadOnlyList<MobileExamDto> examRows,
		IReadOnlyDictionary<Guid, PublishedReportCard> cards, Guid subjectId, MobilePlacement p)
	{
		// Scope all legacy queries to the released results on this page, never to individual rows.
		var legacyExamIds = rows.Where(row => row.Status == "published" && !cards.ContainsKey(row.Id)).Select(row => row.ExamId).ToArray();
		List<ExamMark> legacyMarks = legacyExamIds.Length == 0 ? [] : await marks.GetListAsync(x => x.TenantId == CurrentTenant.Id &&
			x.StudentId == p.Student.Id && x.DivisionId == p.DivisionId && x.SubjectId == subjectId && x.IsPublished &&
			Enumerable.Contains(legacyExamIds, x.ExamId));
		var marksByExam = legacyMarks.ToDictionary(mark => mark.ExamId);
		List<Exam> legacyExams = legacyExamIds.Length == 0 ? [] : await AsyncExecuter.ToListAsync((await examRepository.WithDetailsAsync(exam => exam.ExamSubjects))
			.Where(exam => exam.TenantId == CurrentTenant.Id && Enumerable.Contains(legacyExamIds, exam.Id)));
		var examsById = legacyExams.ToDictionary(exam => exam.Id);
		var scaleIds = legacyExams.SelectMany(exam => exam.ExamSubjects.Where(paper => paper.SubjectId == subjectId)
			.Select(paper => paper.GradeScalingId).Append(exam.GradingScaleId)).OfType<Guid>().Distinct().ToArray();
		var scales = await ReadScalesAsync(scaleIds);
		var papersByExam = examRows.ToDictionary(exam => exam.Id, exam => exam.Schedule.First(paper => paper.SubjectId == subjectId));
		foreach (var row in rows)
		{
			// A subject history carries only the selected subject's metrics.
			row.OverallObtained = row.OverallTotal = row.Percentage = null;
			row.Grade = row.PassStatus = null;
			row.Rank = null;
			if (row.Status != "published") continue;

			if (cards.TryGetValue(row.Id, out var publication))
			{
				var selected = ReportCardPilotBuilder.Read(publication.Json).Rows.SelectMany(item => item.ComponentRows ?? [item])
					.SingleOrDefault(item => item.SubjectId == subjectId);
				if (selected != null) row.Subjects = [ToCardSubject(selected, subjectId)];
			}
			else if (marksByExam.TryGetValue(row.ExamId, out var mark) && examsById.TryGetValue(row.ExamId, out var exam))
			{
				var paper = papersByExam[row.ExamId];
				row.Subjects = [ToLegacySubject(paper, mark, exam, scales)];
			}
		}
	}

	private async Task<List<MobileResultDto>> ReadLegacyRowsAsync(MobilePlacement p, IReadOnlyList<MobileExamDto> examRows)
	{
		if (examRows.Count == 0) return [];
		var examIds = examRows.Select(x => x.Id).ToArray();
		var published = await headers.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.DivisionId == p.DivisionId && Enumerable.Contains(examIds, x.ExamId) &&
			(x.Status == ExamResultStatus.Published || x.Status == ExamResultStatus.Frozen));
		var headerIds = published.Select(x => x.Id).ToArray();
		var snapshots = await AsyncExecuter.ToListAsync((await details.GetQueryableAsync())
			.Where(x => x.TenantId == CurrentTenant.Id && x.StudentId == p.Student.Id && x.DivisionId == p.DivisionId &&
				Enumerable.Contains(headerIds, x.ResultHeaderId))
			.Select(x => new { x.ResultHeaderId, x.ExamId, x.ResultStatus, x.TotalObtainedMarks, x.TotalMaxMarks, x.Percentage, x.Grade, x.ClassRank }));
		return examRows.Where(x => x.Status == "completed" || published.Any(h => h.ExamId == x.Id)).Select(e =>
		{
			var header = published.SingleOrDefault(x => x.ExamId == e.Id);
			var detail = header == null ? null : snapshots.SingleOrDefault(x => x.ResultHeaderId == header.Id && x.ExamId == e.Id);
			var released = detail != null && detail.ResultStatus != ExamStudentResultStatus.Withheld && e.ResultStatus == "published";
			return new MobileResultDto { Id = header?.Id ?? e.Id, ExamId = e.Id, ExamTitle = e.Title, AcademicYear = p.Year.Name,
				StudentName = MobileAcademicContextAppService.Name(p.Student), GradeSection = $"{p.StandardName} - {p.DivisionName}",
				ExamDate = e.Schedule.FirstOrDefault()?.ExamDate, PublishedDate = released ? header?.PublishedOn : null,
				Status = released ? "published" : detail?.ResultStatus == ExamStudentResultStatus.Withheld ? "unavailable" : "pending",
				OverallObtained = released ? detail!.TotalObtainedMarks : null, OverallTotal = released ? detail!.TotalMaxMarks : null,
				Percentage = released ? detail!.Percentage : null, Grade = released ? detail!.Grade : null, PassStatus = released ? detail!.ResultStatus.ToString() : null,
				Rank = released ? detail!.ClassRank : null };
		}).ToList();
	}

	public async Task<MobileResultDto> GetAsync(Guid id, MobileAcademicInput input)
	{
		var p = await context.ResolveAsync(input);
		var publication = await FindPublishedCardAsync(id, p);
		if (publication == null) return await GetLegacyResultAsync(id, input, p);

		var card = ReportCardPilotBuilder.Read(publication.Json);
		var result = ToPublishedResult(publication, card, p);
		var legacySubjects = (await GetLegacyResultAsync(id, input, p)).Subjects.ToDictionary(subject => subject.SubjectId);
		result.Subjects = card.Rows.SelectMany(row => row.ComponentRows ?? [row])
			.Where(row => row.SubjectId.HasValue)
			.Select(row =>
			{
				var subjectId = row.SubjectId!.Value;
				var legacy = legacySubjects.GetValueOrDefault(subjectId);
				return ToCardSubject(row, subjectId, legacy);
			})
			.ToList();
		return result;
	}

	private async Task<MobileResultDto> GetLegacyResultAsync(Guid id, MobileAcademicInput input, MobilePlacement p)
	{
		var dto = (await ReadLegacyRowsAsync(p, await exams.ReadDtosAsync(p))).SingleOrDefault(row => row.Id == id)
			?? throw new EntityNotFoundException(typeof(ExamResultHeader), id);
		if (dto.Status != "published") return dto;
		var exam = await exams.GetAsync(dto.ExamId, input);
		var publishedMarks = await marks.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.StudentId == p.Student.Id && x.ExamId == dto.ExamId && x.IsPublished && x.DivisionId == p.DivisionId);
		var releasedStudents = (await details.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.ResultHeaderId == dto.Id && x.DivisionId == p.DivisionId && x.ResultStatus != ExamStudentResultStatus.Withheld)).Select(x => x.StudentId).ToArray();
		var classMarks = await marks.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.ExamId == dto.ExamId && x.IsPublished && x.DivisionId == p.DivisionId && !x.IsAbsent && x.MarksObtained.HasValue && Enumerable.Contains(releasedStudents, x.StudentId));
		var examEntity = await examRepository.GetAsync(dto.ExamId, includeDetails: true);
		var scaleIds = examEntity.ExamSubjects.Select(subject => subject.GradeScalingId)
			.Append(examEntity.GradingScaleId).OfType<Guid>().Distinct().ToArray();
		var scales = await ReadScalesAsync(scaleIds);
		dto.Subjects = exam.Schedule.Select(s =>
		{
			var mark = publishedMarks.SingleOrDefault(x => x.SubjectId == s.SubjectId);
			var scores = classMarks.Where(x => x.SubjectId == s.SubjectId && s.TotalMarks > 0).Select(x => x.MarksObtained!.Value / s.TotalMarks!.Value * 100).ToList();
			return ToLegacySubject(s, mark, examEntity, scales) with
			{
				ClassAverage = scores.Count == 0 ? null : Math.Round(scores.Average(), 2),
				HighestPercentage = scores.Count == 0 ? null : Math.Round(scores.Max(), 2)
			};
		}).ToList();
		return dto;
	}

	private async Task<Dictionary<Guid, GradingScale>> ReadScalesAsync(Guid[] scaleIds)
	{
		if (scaleIds.Length == 0) return [];
		var query = await gradingScales.WithDetailsAsync(scale => scale.GradeRanges);
		return (await AsyncExecuter.ToListAsync(query.Where(scale => Enumerable.Contains(scaleIds, scale.Id))))
			.ToDictionary(scale => scale.Id);
	}

	private static MobileSubjectResultDto ToCardSubject(ReportCardPilotRowDto row, Guid subjectId, MobileSubjectResultDto? legacy = null) =>
		new(subjectId, row.Subject, (double?)row.Obtained, (double)row.Maximum,
			row.Obtained.HasValue && row.Maximum > 0 ? (double)Math.Round(row.Obtained.Value / row.Maximum * 100, 2) : null,
			row.Status.ToLowerInvariant(), legacy?.TeacherRemark, legacy?.ClassAverage, legacy?.HighestPercentage, row.Grade);

	private static MobileSubjectResultDto ToLegacySubject(MobileExamSubjectDto paper, ExamMark? mark, Exam exam,
		IReadOnlyDictionary<Guid, GradingScale> scales)
	{
		var subjectScaleId = exam.ExamSubjects.FirstOrDefault(subject => subject.SubjectId == paper.SubjectId)?.GradeScalingId;
		var scale = scales.GetValueOrDefault(subjectScaleId ?? Guid.Empty) ?? scales.GetValueOrDefault(exam.GradingScaleId ?? Guid.Empty);
		var scaleTotal = scale != null && double.TryParse(scale.TotalMarks, out var parsedTotal) ? parsedTotal : 100.0;
		var grade = mark is { IsAbsent: false, MarksObtained: double obtained } && paper.TotalMarks is double maximum && maximum > 0
			? ExamResultAppService.ComputeGrade(obtained, maximum, scale?.GradeRanges, scaleTotal) : null;
		return new(paper.SubjectId, paper.SubjectName, mark?.MarksObtained, paper.TotalMarks,
			mark?.MarksObtained != null && paper.TotalMarks > 0 ? Math.Round(mark.MarksObtained.Value / paper.TotalMarks.Value * 100, 2) : null,
			mark == null ? null : mark.IsAbsent ? "absent" : paper.PassingMarks.HasValue && mark.MarksObtained.HasValue ? mark.MarksObtained >= paper.PassingMarks ? "pass" : "fail" : null,
			mark?.Feedback, Grade: grade);
	}
	public async Task<MobileSubjectResultDto> GetSubjectAsync(Guid id, Guid subjectId, MobileAcademicInput input) =>
		(await GetAsync(id, input)).Subjects.SingleOrDefault(x => x.SubjectId == subjectId) ?? throw new EntityNotFoundException(typeof(ExamMark), subjectId);

	public async Task<MobileFileDto> DownloadReportCardAsync(Guid id, MobileAcademicInput input)
	{
		var p = await context.ResolveAsync(input);
		var publication = await FindPublishedCardAsync(id, p);
		if (publication != null)
		{
			var card = ReportCardPilotBuilder.Read(publication.Json);
			return new(ReportCardPilotPdfRenderer.Render(card, publication.PublishedAt),
				$"report-card-{publication.ExamId:N}.pdf", "application/pdf");
		}

		var result = await GetLegacyResultAsync(id, input, p);
		if (result.Status != "published") throw MobileAcademicContextAppService.Invalid("The report card is not published.");
		var bytes = Document.Create(document => document.Page(page =>
		{
			page.Margin(36);
			page.DefaultTextStyle(x => x.FontSize(11));
			page.Header().Text(CurrentTenant.Name ?? "School").FontSize(18).Bold();
			page.Content().Column(column =>
			{
				column.Spacing(12);
				column.Item().Text($"{result.ExamTitle} | {result.AcademicYear}").Bold();
				column.Item().Text($"{MobileAcademicContextAppService.Name(p.Student)} | {p.StandardName} - {p.DivisionName}");
				column.Item().Table(table =>
				{
					table.ColumnsDefinition(c => { c.RelativeColumn(3); c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn(); });
					table.Header(h => { foreach (var title in new[] { "Subject", "Marks", "Maximum", "Status" }) h.Cell().Padding(5).Text(title).Bold(); });
					foreach (var subject in result.Subjects)
					{
						table.Cell().Padding(5).Text(subject.SubjectName);
						table.Cell().Padding(5).Text(subject.ObtainedMarks?.ToString("0.##") ?? "Unavailable");
						table.Cell().Padding(5).Text(subject.TotalMarks?.ToString("0.##") ?? "Unavailable");
						table.Cell().Padding(5).Text(subject.Status ?? "Unavailable");
					}
				});
				column.Item().Text($"Total: {result.OverallObtained:0.##}/{result.OverallTotal:0.##} | {result.Percentage:0.##}% | Grade: {result.Grade}").Bold();
				column.Item().Text($"Result: {result.PassStatus} | Published: {result.PublishedDate:yyyy-MM-dd}");
			});
			page.Footer().AlignCenter().Text(t => { t.Span("Page "); t.CurrentPageNumber(); });
		})).GeneratePdf();
		return new(bytes, $"report-card-{result.ExamId:N}.pdf", "application/pdf");
	}

	private async Task<PublishedReportCard?> FindPublishedCardAsync(Guid id, MobilePlacement p)
	{
		var publication = await AsyncExecuter.SingleOrDefaultAsync(await GetPublishedCardsQueryAsync(p, id));
		if (publication == null) return null;
		var examDate = await exams.ReadVisibleExamDateAsync(p, publication.ExamId);
		return examDate.HasValue ? publication with { ExamDate = examDate } : null;
	}

	private async Task<IQueryable<PublishedReportCard>> GetPublishedCardsQueryAsync(MobilePlacement p, Guid? headerId = null, Guid[]? examIds = null)
	{
		var tenantId = CurrentTenant.Id;
		var releasedHeaders = (await headers.GetQueryableAsync()).Where(header => header.TenantId == tenantId &&
			header.DivisionId == p.DivisionId && (header.Status == ExamResultStatus.Published || header.Status == ExamResultStatus.Frozen));
		if (headerId.HasValue) releasedHeaders = releasedHeaders.Where(header => header.Id == headerId.Value);
		if (examIds != null) releasedHeaders = releasedHeaders.Where(header => Enumerable.Contains(examIds, header.ExamId));

		return from header in releasedHeaders
			join detail in await details.GetQueryableAsync() on header.Id equals detail.ResultHeaderId
			join exam in await examRepository.GetQueryableAsync() on header.ExamId equals exam.Id
			where detail.TenantId == tenantId && detail.StudentId == p.Student.Id && detail.DivisionId == p.DivisionId &&
				detail.ExamId == exam.Id && exam.TenantId == tenantId && exam.StandardId == p.StandardId &&
				detail.ResultStatus != ExamStudentResultStatus.Withheld && detail.ReportCardJson != null && detail.ReportCardPublishedAt.HasValue
			orderby header.Id
			select new PublishedReportCard(header.Id, exam.Id, detail.ReportCardPublishedAt!.Value, detail.ReportCardJson!, detail.ClassRank);
	}

	private static MobileResultDto ToPublishedResult(PublishedReportCard publication, ReportCardPilotCardDto card, MobilePlacement p) => new()
	{
		Id = publication.HeaderId,
		ExamId = publication.ExamId,
		ExamTitle = card.TermName,
		AcademicYear = p.Year.Name,
		StudentName = card.StudentName,
		GradeSection = $"{card.ClassName} - {card.DivisionName}",
		ExamDate = publication.ExamDate,
		PublishedDate = publication.PublishedAt,
		Status = "published",
		OverallObtained = (double)card.ObtainedMarks,
		OverallTotal = (double)card.TotalMarks,
		Percentage = (double)card.Percentage,
		Grade = card.Grade,
		PassStatus = card.Result,
		Rank = publication.Rank
	};

	private sealed record PublishedReportCard(Guid HeaderId, Guid ExamId, DateTime PublishedAt, string Json, int? Rank)
	{
		public DateTime? ExamDate { get; init; }
	}
}
