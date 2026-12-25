using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.HomeworkAssignment;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Mobile;

public partial class MobileHomeworkAppService
{
	private sealed class WorkListRow
	{
		public Guid Id { get; set; }
		public Guid SubjectId { get; set; }
		public string Title { get; set; } = "";
		public bool IsAssignment { get; set; }
		public SubmissionType SubmissionType { get; set; }
		public DateTime Assigned { get; set; }
		public DateTime Due { get; set; }
		public bool Closed { get; set; }
		public decimal? TotalMarks { get; set; }
		public Guid? CreatorId { get; set; }
	}

	public async Task<MobilePage<MobileHomeworkDto>> GetListAsync(MobileListInput input)
	{
		var p = await context.ResolveAsync(input);
		if (input.PageNumber < 1 || input.PageSize is < 1 or > 100)
			throw MobileAcademicContextAppService.Invalid("Supply a valid page and a page size between 1 and 100.");
		if (input.DueDateTo < input.DueDateFrom)
			throw MobileAcademicContextAppService.Invalid("Supply an ordered due date range.");
		var now = Clock.Now;
		var assigned = (await context.GetSubjectsAsync(p))
			.Where(x => !input.SubjectId.HasValue || x.SubjectId == input.SubjectId).ToList();
		// Older assignments and homework can store the assigned subject ID instead of the subject master ID.
		var canonicalIds = assigned.ToDictionary(x => x.Id, x => x.SubjectId);
		foreach (var subject in assigned) canonicalIds[subject.SubjectId] = subject.SubjectId;
		var result = new MobilePage<MobileHomeworkDto> { StudentId = p.Student.Id, AcademicYearId = p.Year.Id,
			PageNumber = input.PageNumber, PageSize = input.PageSize };
		if (canonicalIds.Count == 0) return result;

		var selected = canonicalIds.Keys.ToArray();
		var work = await QueryListAsync(p, selected, now);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			work = work.Where(x => x.Title.ToLower().Contains(search));
		}
		if (input.Type == "homework") work = work.Where(x => !x.IsAssignment);
		if (input.Type == "assignment") work = work.Where(x => x.IsAssignment);
		work = FilterDates(work, input);
		var submissionQuery = (await submissions.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id && x.StudentId == p.Student.Id);
		work = FilterStatus(work, submissionQuery, input, now);

		result.TotalCount = await AsyncExecuter.CountAsync(work);
		var skip = (long)(input.PageNumber - 1) * input.PageSize;
		if (skip >= result.TotalCount) return result;
		var rows = await AsyncExecuter.ToListAsync(work.OrderBy(x => x.Due).ThenBy(x => x.Id)
			.ThenBy(x => x.IsAssignment).Skip((int)skip).Take(input.PageSize));
		var ids = rows.Select(x => x.Id).ToArray();
		var responses = await AsyncExecuter.ToListAsync(submissionQuery.Where(x =>
			(x.HomeworkAssignmentId.HasValue && Enumerable.Contains(ids, x.HomeworkAssignmentId.Value)) ||
			(x.AssignmentId.HasValue && Enumerable.Contains(ids, x.AssignmentId.Value))));
		var subjectIds = rows.Select(x => canonicalIds[x.SubjectId]).Distinct().ToArray();
		var names = (await subjects.GetListAsync(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(subjectIds, x.Id)))
			.ToDictionary(x => x.Id, x => x.Name);
		var actorIds = rows.Where(x => x.CreatorId.HasValue).Select(x => x.CreatorId!.Value).Distinct().ToArray();
		var actors = (await users.GetListAsync(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(actorIds, x.Id)))
			.ToDictionary(x => x.Id, x => string.Join(" ", new[] { x.Name, x.Surname }.Where(n => !string.IsNullOrWhiteSpace(n))));
		var codes = assigned.ToDictionary(x => x.SubjectId, x => x.SubjectCode);
		result.Items = rows.Select(row =>
		{
			var w = new Work(row.Id, canonicalIds[row.SubjectId], row.Title, "", row.IsAssignment ? "assignment" : "homework",
				row.SubmissionType, row.Assigned, row.Due, row.Closed, row.TotalMarks, null, row.CreatorId);
			var dto = Map(w, responses.SingleOrDefault(s => (s.AssignmentId ?? s.HomeworkAssignmentId) == w.Id),
				names.GetValueOrDefault(w.SubjectId, ""), p, now);
			dto.TeacherName = w.CreatorId.HasValue ? actors.GetValueOrDefault(w.CreatorId.Value, "") : "";
			dto.SubjectCode = codes.GetValueOrDefault(w.SubjectId, "");
			return dto;
		}).ToList();
		return result;
	}

	private async Task<IQueryable<WorkListRow>> QueryListAsync(MobilePlacement p, Guid[] selected, DateTime now)
	{
		var homeworkQuery = MobileHomeworkVisibility.Homework(await homework.GetQueryableAsync(), p, CurrentTenant.Id, selected, now)
			.Select(x => new WorkListRow
			{
				Id = x.Id, SubjectId = x.SubjectId, Title = x.Title, IsAssignment = false, SubmissionType = x.SubmissionType,
				Assigned = x.DivisionSchedules.Where(s => s.DivisionId == p.DivisionId).Select(s => s.PublishedAt).FirstOrDefault() ?? x.CreationTime,
				Due = x.DivisionSchedules.Where(s => s.DivisionId == p.DivisionId).Select(s => (DateTime?)s.DueDate).FirstOrDefault() ?? x.DueDate ?? x.CreationTime,
				Closed = x.Status == HomeworkStatus.Closed, TotalMarks = null, CreatorId = x.CreatorId
			});
		var assignmentQuery = MobileHomeworkVisibility.Assignments(await assignments.GetQueryableAsync(), p, CurrentTenant.Id, selected, now)
			.Select(x => new WorkListRow
			{
				Id = x.Id, SubjectId = x.SubjectId, Title = x.Title, IsAssignment = true, SubmissionType = x.SubmissionType,
				Assigned = x.DivisionSchedules.Where(s => s.DivisionId == p.DivisionId).Select(s => s.PublishedAt).FirstOrDefault() ?? x.CreationTime,
				Due = x.DivisionSchedules.Where(s => s.DivisionId == p.DivisionId).Select(s => s.DueDate).First(),
				Closed = x.Status == AssignmentStatus.Closed, TotalMarks = x.TotalMarks, CreatorId = x.CreatorId
			});
		return homeworkQuery.Concat(assignmentQuery);
	}

	private static IQueryable<WorkListRow> FilterDates(IQueryable<WorkListRow> query, MobileListInput input)
	{
		// Convert school-calendar bounds to UTC before querying. The inclusive date filter matches every day the task is active.
		if (input.Date.HasValue || input.Tab == "today")
		{
			var date = input.Date ?? DateOnly.FromDateTime(MobileAcademicContextAppService.SchoolToday);
			var start = SchoolDayStart(date);
			query = query.Where(x => x.Due >= start);
			if (date != DateOnly.MaxValue)
			{
				var end = SchoolDayStart(date.AddDays(1));
				query = query.Where(x => x.Assigned < end);
			}
		}
		if (input.DueDateFrom is { } from)
		{
			var start = SchoolDayStart(from);
			query = query.Where(x => x.Due >= start);
		}
		if (input.DueDateTo is { } to && to != DateOnly.MaxValue)
		{
			var end = SchoolDayStart(to.AddDays(1));
			query = query.Where(x => x.Due < end);
		}
		return query;
	}

	private static DateTime SchoolDayStart(DateOnly date) => date == DateOnly.MinValue
		? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)
		: date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(-330);

	private static IQueryable<WorkListRow> FilterStatus(IQueryable<WorkListRow> query,
		IQueryable<StudentSubmissionEntity> submissions, MobileListInput input, DateTime now)
	{
		if (string.IsNullOrEmpty(input.Status) && input.Tab is not ("completed" or "pending") && string.IsNullOrEmpty(input.StatusGroup))
			return query;
		// Match Map's status rules (including MobileSubmissionRules.CanEdit for submitted/late responses).
		var rows = from work in query
			join response in submissions on (Guid?)work.Id equals response.AssignmentId ?? response.HomeworkAssignmentId into responses
			from response in responses.DefaultIfEmpty()
			let status = response != null && response.Status == SubmissionStatus.Draft ? "draft" :
				response != null && response.Status == SubmissionStatus.Reviewed ? "checked" :
				response != null && response.Status == SubmissionStatus.Excused ? "completed" :
				response != null && response.Status == SubmissionStatus.NeedsReview && response.SubmissionDate.HasValue
					? now <= work.Due && !work.Closed ? "submittedEditable" : "submitted" :
				response != null && (response.Status == SubmissionStatus.Submitted || response.Status == SubmissionStatus.Late)
					? now <= work.Due && !work.Closed && !response.ReviewedAt.HasValue ? "submittedEditable" : "submitted"
					: now > work.Due ? "late" : "pending"
			select new { Work = work, Status = status };
		if (!string.IsNullOrEmpty(input.Status)) rows = rows.Where(x => x.Status == input.Status);
		if (input.Tab == "completed") rows = rows.Where(x => x.Status == "completed" || x.Status == "checked" || x.Status == "submitted");
		if (input.Tab == "pending") rows = rows.Where(x => x.Status == "pending" || x.Status == "draft" || x.Status == "late" || x.Status == "submittedEditable");
		if (input.StatusGroup == "pending") rows = rows.Where(x => x.Status == "pending" || x.Status == "draft" || x.Status == "late");
		if (input.StatusGroup == "submitted") rows = rows.Where(x => x.Status == "submitted" || x.Status == "submittedEditable" || x.Status == "completed");
		if (input.StatusGroup == "reviewed") rows = rows.Where(x => x.Status == "checked" || x.Status == "returned");
		return rows.Select(x => x.Work);
	}
}
