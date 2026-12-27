using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.SeatAllocation;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms.Services;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Mobile;

[Authorize]
[RemoteService(false)]
public class MobileExamAppService(MobileAcademicContextAppService context, PublishedStudentExamReader exams,
	IRepository<ExamSeatAllocation, Guid> seats, IRepository<ExamSeatingPlanSubject, Guid> planSubjects,
	IRepository<ExamSeatingPublication, Guid> publications, IRepository<Room, Guid> rooms,
	MobileSyllabusAppService syllabus, MobileAttachmentStore files) : ApplicationService, IMobileExamAppService
{
	public async Task<List<MobileExamDto>> ReadDtosAsync(MobilePlacement p, Guid? subjectId = null, bool useSubjectScheduleStatus = false)
	{
		var utcNow = Clock.Now;
		var today = ExamScheduleStatusResolver.GetInstitutionNow(utcNow).Date;
		var visible = await ReadVisiblePapersAsync(p, subjectId: subjectId);
		var names = await exams.ReadSubjectNamesAsync(visible.SelectMany(row => row.Papers)
			.Where(paper => !subjectId.HasValue || paper.SubjectId == subjectId.Value));
		var results = await exams.ReadResultsAsync(p, visible.Select(row => row.Exam.Id).ToArray());
		return visible.Select(row =>
		{
			var schedule = row.Papers
				.Where(x => !subjectId.HasValue || MatchesSubject(x, subjectId.Value, p))
				.Select(x => new MobileExamSubjectDto { Id = x.Id, SubjectId = x.SubjectId, SubjectName = names.GetValueOrDefault(x.SubjectId, ""), ExamDate = x.ExamDate,
					StartTime = x.StartTime, EndTime = x.EndTime, TotalMarks = x.TotalMarks, PassingMarks = x.PassingMarks, Notes = x.Notes }).ToList();
			var window = ExamScheduleStatusResolver.GetWindow(row.Exam.ExamSubjects.Select(x => (x.ExamDate, x.StartTime, x.EndTime)));
			var paperWindow = ExamScheduleStatusResolver.GetWindow(schedule.Select(x => (x.ExamDate, x.StartTime, x.EndTime)));
			var status = PublishedStudentExamReader.ScheduleStatus(row.Exam, useSubjectScheduleStatus ? paperWindow : window, utcNow);
			var result = results.GetValueOrDefault(row.Exam.Id);
			var resultStatus = result == null || !result.HasCompleteMarks(row.Papers) ? "pending" :
				result.IsWithheld ? "unavailable" : "published";
			return new MobileExamDto(row.Exam.Id, row.Exam.ExamName, p.Year.Name, $"{p.StandardName} - {p.DivisionName}", status,
				resultStatus, paperWindow.FirstDate.HasValue ? Math.Max(0, (paperWindow.FirstDate.Value - today).Days) : 0, schedule);
		}).OrderBy(x => x.Schedule[0].ExamDate).ThenBy(x => x.Id).ToList();
	}

	internal async Task<DateTime?> ReadVisibleExamDateAsync(MobilePlacement p, Guid examId) =>
		(await ReadVisiblePapersAsync(p, examId)).SingleOrDefault().Papers?.FirstOrDefault()?.ExamDate;

	private static bool MatchesSubject(ExamSubject paper, Guid subjectId, MobilePlacement p) =>
		paper.SubjectId == subjectId && paper.ExamDate.HasValue &&
		paper.ExamDate.Value.Date >= p.Year.StartDate.Date && paper.ExamDate.Value.Date <= p.Year.EndDate.Date;

	private async Task<List<(Exam Exam, List<ExamSubject> Papers)>> ReadVisiblePapersAsync(MobilePlacement p, Guid? examId = null, Guid? subjectId = null)
	{
		var assigned = (await context.GetSubjectsAsync(p)).Select(x => x.SubjectId).ToHashSet();
		if (subjectId.HasValue && !assigned.Contains(subjectId.Value)) return [];
		return (await exams.ReadExamsAsync(p, examId, subjectId: subjectId))
			.Select(exam => (Exam: exam, Papers: PublishedStudentExamReader.ConsumerPapers(exam, assigned, p.AdmissionEffectiveDate)))
			.Where(row => subjectId.HasValue ? row.Papers.Any(paper => MatchesSubject(paper, subjectId.Value, p)) : row.Papers.Count > 0).ToList();
	}

	public async Task<MobilePage<MobileExamDto>> GetListAsync(MobileListInput input)
	{
		var p = await context.ResolveAsync(input);
		var rows = (await ReadDtosAsync(p, input.SubjectId, useSubjectScheduleStatus: input.SubjectId.HasValue))
			.Where(x => string.IsNullOrEmpty(input.Status) || x.Status == input.Status);
		if (input.SubjectId.HasValue && input.Tab == "upcoming") rows = rows.Where(x => x.Status != "completed");
		if (input.SubjectId.HasValue && input.Tab == "past") rows = rows.Where(x => x.Status == "completed")
			.OrderByDescending(x => x.Schedule[0].ExamDate).ThenBy(x => x.Id);
		if (!string.IsNullOrWhiteSpace(input.Search)) rows = rows.Where(x => x.Title.Contains(input.Search.Trim(), StringComparison.OrdinalIgnoreCase));
		return MobileAcademicContextAppService.Page(rows, input, p);
	}
	public async Task<MobileExamDto> GetAsync(Guid id, MobileAcademicInput input)
	{
		var p = await context.ResolveAsync(input);
		return (await ReadDtosAsync(p)).SingleOrDefault(x => x.Id == id) ?? throw new EntityNotFoundException(typeof(Exam), id);
	}
	public async Task<MobileExamSubjectDto> GetPreparationAsync(Guid id, Guid scheduleId, MobileAcademicInput input) =>
		(await GetAsync(id, input)).Schedule.SingleOrDefault(x => x.Id == scheduleId) ?? throw new EntityNotFoundException(typeof(ExamSubject), scheduleId);

	public async Task<MobileSeatingDto> GetSeatingAsync(Guid id, Guid scheduleId, MobileAcademicInput input)
	{
		await GetPreparationAsync(id, scheduleId, input);
		var p = await context.ResolveAsync(input);
		if (!await publications.AnyAsync(x => x.TenantId == CurrentTenant.Id && x.ExamId == id)) return new("notPublished", null, null, null, p.RollNumber);
		var plans = (await planSubjects.GetListAsync(x => x.TenantId == CurrentTenant.Id && x.ExamId == id && x.ExamSubjectId == scheduleId)).Select(x => x.SeatingPlanId).ToArray();
		var seat = await seats.FindAsync(x => x.TenantId == CurrentTenant.Id && x.ExamId == id && x.StudentId == p.Student.Id && Enumerable.Contains(plans, x.SeatingPlanId));
		if (seat == null) return new("notAllocated", null, null, null, p.RollNumber);
		var room = await rooms.GetAsync(seat.RoomId);
		var positions = RoomSeatingLayout.GetSeats(room)
			.GroupBy(position => (position.Row, position.Column))
			.SelectMany(group => group.Select((position, index) => new MobileSeatPositionDto(
				position.SeatNumber, position.Row, position.Column, index)))
			.ToList();
		return new("available", room.RoomName, seat.SeatNumber, null, p.RollNumber, positions);
	}

	public async Task<List<MobileAttachmentDto>> GetResourcesAsync(Guid id, Guid scheduleId, MobileAcademicInput input, string type)
	{
		var subject = await GetPreparationAsync(id, scheduleId, input);
		var p = await context.ResolveAsync(input);
		// Only explicitly classified, published resources are preparation material. No inferred exam portion.
		return (await syllabus.ReadResourcesAsync(p, subject.SubjectId)).Where(x => x.ResourceType.Equals(type, StringComparison.OrdinalIgnoreCase))
			.Select(x => new MobileAttachmentDto(x.Id, x.Title, $"/api/mobile/v1/exams/{id}/subjects/{scheduleId}/resources/{x.Id}/download?studentId={p.Student.Id}&academicYearId={p.Year.Id}", x.ContentType, x.Size, x.FileName)).ToList();
	}
	public async Task<MobileFileDto> DownloadAsync(Guid id, Guid scheduleId, Guid resourceId, MobileAcademicInput input)
	{
		var subject = await GetPreparationAsync(id, scheduleId, input);
		var p = await context.ResolveAsync(input);
		var resource = (await syllabus.ReadResourcesAsync(p, subject.SubjectId)).SingleOrDefault(x => x.Id == resourceId)
			?? throw new EntityNotFoundException(typeof(LearningResource), resourceId);
		return await files.DownloadPublishedAsync(resource.BlobName, resource.FileName, resource.ContentType);
	}
}
