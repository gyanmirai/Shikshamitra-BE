using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Mobile;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace ShikshaMitra.Academic.StudentAcademic360;

/// <summary>Reads published learning tasks after the caller has authorized the selected placement.</summary>
public sealed class StudentProfileLearningTaskReader(
	StudentAcademicSubjectReader subjectReader,
	IRepository<Subject, Guid> subjects,
	IRepository<HomeworkAssignmentEntity, Guid> homework,
	IRepository<AssignmentEntity, Guid> assignments,
	IRepository<StudentSubmissionEntity, Guid> submissions,
	ICurrentTenant tenant,
	IAsyncQueryableExecuter executer,
	IClock clock) : ITransientDependency
{
	public async Task<(IReadOnlyList<StudentProfileLearningTaskDto> Items, int TotalCount, IReadOnlyList<StudentProfileLearningTaskSubjectDto> Subjects)>
		GetListAsync(MobilePlacement placement, int pageNumber, int pageSize, string? status, Guid? subjectId)
	{
		var academicSubjects = await ReadSubjectIdsAsync(placement);
		var names = await ReadSubjectNamesAsync(academicSubjects);
		var options = names.Select(name => new StudentProfileLearningTaskSubjectDto(name.Key, name.Value))
			.OrderBy(subject => subject.Name).ThenBy(subject => subject.Id).ToList();
		var selectedIds = academicSubjects.Where(entry => !subjectId.HasValue || entry.Value == subjectId.Value)
			.Select(entry => entry.Key).ToArray();
		if (selectedIds.Length == 0) return ([], 0, options);

		var now = clock.Now;
		var query = WithStatus(await ReadAsync(placement, selectedIds, now), now);
		if (!string.IsNullOrEmpty(status)) query = query.Where(row => row.Status == status);
		var total = await executer.CountAsync(query);
		var offset = (int)Math.Min((long)(pageNumber - 1) * pageSize, int.MaxValue);
		if (offset >= total) return ([], total, options);

		var items = await executer.ToListAsync(query.OrderBy(row => row.Task.DueDate).ThenBy(row => row.Task.Id)
			.Skip(offset).Take(pageSize));
		return (items.Select(row =>
		{
			var canonicalId = academicSubjects[row.Task.SubjectId];
			return Map(row, canonicalId, names.GetValueOrDefault(canonicalId, string.Empty));
		}).ToList(), total, options);
	}

	public async Task<StudentProfileLearningTaskDto> GetAsync(MobilePlacement placement, Guid id)
	{
		var academicSubjects = await ReadSubjectIdsAsync(placement);
		if (academicSubjects.Count == 0) throw new EntityNotFoundException(typeof(HomeworkAssignmentEntity), id);

		var now = clock.Now;
		var query = WithStatus(await ReadAsync(placement, academicSubjects.Keys.ToArray(), now, id), now);
		var task = await executer.SingleOrDefaultAsync(query) ?? throw new EntityNotFoundException(typeof(HomeworkAssignmentEntity), id);
		var subjectId = academicSubjects[task.Task.SubjectId];
		var subject = await subjects.FindAsync(subject => subject.Id == subjectId && subject.TenantId == tenant.Id);
		return Map(task, subjectId, subject?.Name ?? string.Empty);
	}

	private async Task<Dictionary<Guid, Guid>> ReadSubjectIdsAsync(MobilePlacement placement)
	{
		var assigned = await subjectReader.GetSubjectsAsync(placement);
		// Some older tasks store the class's subject assignment ID instead of the subject ID.
		var ids = assigned.ToDictionary(subject => subject.Id, subject => subject.SubjectId);
		foreach (var subject in assigned) ids[subject.SubjectId] = subject.SubjectId;
		return ids;
	}

	private async Task<Dictionary<Guid, string>> ReadSubjectNamesAsync(Dictionary<Guid, Guid> academicSubjects)
	{
		var ids = academicSubjects.Values.Distinct().ToArray();
		if (ids.Length == 0) return [];

		return (await subjects.GetListAsync(subject => subject.TenantId == tenant.Id && Enumerable.Contains(ids, subject.Id)))
			.ToDictionary(subject => subject.Id, subject => subject.Name);
	}

	private async Task<IQueryable<TaskRow>> ReadAsync(MobilePlacement placement, Guid[] subjectIds, DateTime now, Guid? taskId = null)
	{
		var divisionId = placement.DivisionId;
		var studentId = placement.Student.Id;
		var tenantId = tenant.Id;
		var includeDetails = taskId.HasValue;
		var studentResponses = (await submissions.GetQueryableAsync())
			.Where(response => response.TenantId == tenantId && response.StudentId == studentId && response.DivisionId == divisionId);
		var homeworkQuery = MobileHomeworkVisibility.Homework(await homework.GetQueryableAsync(), placement, tenantId, subjectIds, now);
		var assignmentQuery = MobileHomeworkVisibility.Assignments(await assignments.GetQueryableAsync(), placement, tenantId, subjectIds, now);
		if (taskId.HasValue)
		{
			homeworkQuery = homeworkQuery.Where(task => task.Id == taskId.Value);
			assignmentQuery = assignmentQuery.Where(task => task.Id == taskId.Value);
		}

		var homeworkRows = from task in homeworkQuery
			join response in studentResponses.Where(row => !row.AssignmentId.HasValue)
				on (Guid?)task.Id equals response.HomeworkAssignmentId into responses
			from response in responses.DefaultIfEmpty()
			let schedules = task.DivisionSchedules.Where(row => row.DivisionId == divisionId && row.IsPublished)
			select new TaskRow
			{
				Id = task.Id, SubjectId = task.SubjectId, Title = task.Title, Type = "homework",
				AssignedDate = schedules.Select(row => row.PublishedAt).FirstOrDefault() ?? task.CreationTime,
				DueDate = schedules.Select(row => (DateTime?)row.DueDate).FirstOrDefault() ?? task.DueDate ?? task.CreationTime,
				Closed = task.Status == HomeworkStatus.Closed,
				ResponseStatus = response == null ? null : response.Status,
				SubmittedAt = response == null ? null : response.SubmissionDate,
				ReviewedAt = response == null ? null : response.ReviewedAt,
				Description = includeDetails ? task.Description : null,
				Feedback = includeDetails && response != null && response.Status == SubmissionStatus.Reviewed ? response.Feedback : null,
				MarksObtained = includeDetails && response != null && response.Status == SubmissionStatus.Reviewed ? response.Marks : null,
				TotalMarks = null
			};

		var assignmentRows = from task in assignmentQuery
			join response in studentResponses.Where(row => row.AssignmentId.HasValue)
				on (Guid?)task.Id equals response.AssignmentId into responses
			from response in responses.DefaultIfEmpty()
			let schedules = task.DivisionSchedules.Where(row => row.DivisionId == divisionId && row.IsPublished)
			select new TaskRow
			{
				Id = task.Id, SubjectId = task.SubjectId, Title = task.Title, Type = "assignment",
				AssignedDate = schedules.Select(row => row.PublishedAt).FirstOrDefault() ?? task.CreationTime,
				DueDate = schedules.Select(row => (DateTime?)row.DueDate).FirstOrDefault() ?? task.CreationTime,
				Closed = task.Status == AssignmentStatus.Closed,
				ResponseStatus = response == null ? null : response.Status,
				SubmittedAt = response == null ? null : response.SubmissionDate,
				ReviewedAt = response == null ? null : response.ReviewedAt,
				Description = includeDetails ? task.Description : null,
				Feedback = includeDetails && response != null && response.Status == SubmissionStatus.Reviewed ? response.Feedback : null,
				MarksObtained = includeDetails && response != null && response.Status == SubmissionStatus.Reviewed ? response.Marks : null,
				TotalMarks = task.TotalMarks
			};

		return homeworkRows.Concat(assignmentRows);
	}

	// Keep list filtering in SQL and use the same states as the student app.
	private static IQueryable<TaskWithStatus> WithStatus(IQueryable<TaskRow> tasks, DateTime now) => tasks.Select(task => new TaskWithStatus
	{
		Task = task,
		Status = task.ResponseStatus == SubmissionStatus.Draft ? "draft" :
			task.ResponseStatus == SubmissionStatus.Reviewed ? "checked" :
			task.ResponseStatus == SubmissionStatus.Excused ? "completed" :
			task.ResponseStatus == SubmissionStatus.NeedsReview && task.SubmittedAt.HasValue ? "submitted" :
			task.ResponseStatus == SubmissionStatus.Submitted || task.ResponseStatus == SubmissionStatus.Late
				? !task.Closed && !task.ReviewedAt.HasValue && now <= task.DueDate ? "submittedEditable" : "submitted"
				: now > task.DueDate ? "late" : "pending"
	});

	private static StudentProfileLearningTaskDto Map(TaskWithStatus row, Guid canonicalSubjectId, string subjectName)
	{
		var task = row.Task;
		return new(task.Id, task.Title, task.Type, canonicalSubjectId, subjectName,
			task.AssignedDate, task.DueDate, row.Status, task.SubmittedAt, task.Description, task.Feedback,
			task.MarksObtained, task.TotalMarks);
	}

	private sealed class TaskWithStatus
	{
		public required TaskRow Task { get; init; }
		public required string Status { get; init; }
	}

	private sealed class TaskRow
	{
		public Guid Id { get; init; }
		public Guid SubjectId { get; init; }
		public required string Title { get; init; }
		public required string Type { get; init; }
		public DateTime AssignedDate { get; init; }
		public DateTime DueDate { get; init; }
		public bool Closed { get; init; }
		public SubmissionStatus? ResponseStatus { get; init; }
		public DateTimeOffset? SubmittedAt { get; init; }
		public DateTimeOffset? ReviewedAt { get; init; }
		public string? Description { get; init; }
		public string? Feedback { get; init; }
		public decimal? MarksObtained { get; init; }
		public decimal? TotalMarks { get; init; }
	}
}
