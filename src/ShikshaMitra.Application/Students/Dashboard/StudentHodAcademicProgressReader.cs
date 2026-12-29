using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.ClassManagement.ChapterProgress;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Dashboard;

public sealed record StudentHodAcademicPath(Guid StandardId, Guid DivisionId, Guid SubjectId, Guid MediumId, Guid AssignedSubjectId)
{
	internal (Guid StandardId, Guid DivisionId, Guid SubjectId) Key => (StandardId, DivisionId, SubjectId);
}

public sealed record StudentHodPendingTask(Guid Id, string Title, string Kind, int PendingCount);

public sealed record StudentHodAcademicProgress(int? CompletedChapters, int? TotalChapters, int? PendingEvaluations,
	int? BehindChapters, IReadOnlyList<StudentHodPendingTask>? PendingTasks,
	IReadOnlyList<StudentHodDashboardChapterDto>? BehindChapterItems);

[RemoteService(false)]
public class StudentHodAcademicProgressReader(IRepository<AssignedSubjectChapter, Guid> chapters,
	IRepository<ChapterProgress, Guid> progress, IRepository<HomeworkAssignmentEntity, Guid> homework,
	IRepository<AssignmentEntity, Guid> assignments, IStudentSubmissionRepository submissions,
	IStudentRepository students, HomeworkAppService homeworkAccess, IUserScopeService userScopes) : ApplicationService
{
	public async Task<IReadOnlyDictionary<(Guid StandardId, Guid DivisionId, Guid SubjectId), StudentHodAcademicProgress>> ReadAsync(
		Guid yearId, IReadOnlyCollection<StudentHodAcademicPath> paths, bool canViewProgress, bool canViewEvaluations)
	{
		if (paths.Count == 0 || !CurrentTenant.Id.HasValue || !CurrentUser.Id.HasValue) return new Dictionary<(Guid, Guid, Guid), StudentHodAcademicProgress>();

		var divisionIds = paths.Select(path => path.DivisionId).Distinct().ToArray();
		var syllabus = canViewProgress ? await ReadSyllabusAsync(paths, divisionIds) : null;
		var evaluations = canViewEvaluations ? await ReadEvaluationsAsync(yearId, paths, divisionIds, CurrentUser.Id.Value) : null;
		return paths.ToDictionary(path => path.Key, path =>
		{
			var chapterCounts = syllabus?.GetValueOrDefault(path.Key);
			var pending = evaluations?[path.Key].ToArray();
			return new StudentHodAcademicProgress(chapterCounts?.Completed, chapterCounts?.Total,
				pending?.Sum(task => task.PendingCount), chapterCounts?.Behind.Count, pending, chapterCounts?.Behind);
		});
	}

	private async Task<Dictionary<(Guid, Guid, Guid), ChapterCounts>> ReadSyllabusAsync(
		IReadOnlyCollection<StudentHodAcademicPath> paths, Guid[] divisionIds)
	{
		var assignedSubjectIds = paths.Select(path => path.AssignedSubjectId).Distinct().ToArray();
		var chapterQuery = (await chapters.GetQueryableAsync()).Where(chapter => chapter.TenantId == CurrentTenant.Id &&
			Enumerable.Contains(assignedSubjectIds, chapter.AssignedSubjectId));
		var chapterRows = await AsyncExecuter.ToListAsync(chapterQuery.Select(chapter => new
			{ chapter.Id, chapter.AssignedSubjectId, chapter.ChapterName, chapter.ChapterNumber, chapter.ChapterStartTime, chapter.ChapterEndTime }));
		var bySubject = chapterRows.ToLookup(chapter => chapter.AssignedSubjectId);
		var allProgress = await AsyncExecuter.ToListAsync((await progress.GetQueryableAsync()).Where(row =>
			Enumerable.Contains(divisionIds, row.DivisionId) && chapterQuery.Any(chapter => chapter.Id == row.ChapterId))
			.Select(row => new { row.ChapterId, row.DivisionId, row.Progress, row.CreationTime, row.Id }));
		var latest = allProgress.GroupBy(row => (row.ChapterId, row.DivisionId)).ToDictionary(group => group.Key,
			group => group.OrderByDescending(row => row.CreationTime).ThenByDescending(row => row.Id).First().Progress);

		return paths.ToDictionary(path => path.Key, path =>
		{
			var statuses = bySubject[path.AssignedSubjectId].Select(chapter => (Chapter: chapter,
				Status: ChapterProgressAppService.CalculateChapterStatus(latest.GetValueOrDefault((chapter.Id, path.DivisionId)),
					chapter.ChapterStartTime == default ? null : chapter.ChapterStartTime.UtcDateTime,
					chapter.ChapterEndTime == default ? null : chapter.ChapterEndTime.UtcDateTime))).ToList();
			var behind = statuses.Where(item => item.Status == "Delayed").OrderBy(item => item.Chapter.ChapterNumber)
				.ThenBy(item => item.Chapter.Id).Select(item => new StudentHodDashboardChapterDto(item.Chapter.Id,
					item.Chapter.ChapterName, item.Chapter.ChapterEndTime == default ? null : item.Chapter.ChapterEndTime)).ToList();
			return new ChapterCounts(statuses.Count, statuses.Count(item => item.Status == "Completed"), behind);
		});
	}

	private async Task<ILookup<(Guid, Guid, Guid), StudentHodPendingTask>> ReadEvaluationsAsync(Guid yearId,
		IReadOnlyCollection<StudentHodAcademicPath> paths, Guid[] divisionIds, Guid userId)
	{
		var standards = paths.Select(path => path.StandardId).Distinct().ToArray();
		var subjects = paths.Select(path => path.SubjectId).Distinct().ToArray();
		var homeworkSubjects = subjects.Concat(paths.Select(path => path.AssignedSubjectId)).Distinct().ToArray();
		var reporteePaths = paths.Select(path => (path.StandardId, path.DivisionId, path.SubjectId, path.MediumId)).ToHashSet();
		var legacyHomeworkSubjects = paths.ToDictionary(path => (path.StandardId, path.DivisionId, path.AssignedSubjectId, path.MediumId),
			path => path.SubjectId);
		var scope = await userScopes.GetUserScopeAsync(userId);
		var activeHomework = await homeworkAccess.ApplyCurrentUserScopeAsync((await homework.GetQueryableAsync())
			.Where(task => task.TenantId == CurrentTenant.Id && task.Status != HomeworkStatus.Closed &&
				(!task.AcademicYearId.HasValue || task.AcademicYearId == yearId) && task.EducationMediumId.HasValue &&
				Enumerable.Contains(standards, task.StandardId) && Enumerable.Contains(homeworkSubjects, task.SubjectId) &&
				(task.HomeworkType == null || task.HomeworkType.EvaluationRequired)));
		var scheduledHomework = from task in activeHomework
			from schedule in task.DivisionSchedules
			where task.Status == HomeworkStatus.Published && schedule.TenantId == CurrentTenant.Id && schedule.IsPublished &&
				Enumerable.Contains(divisionIds, schedule.DivisionId)
			select new { task.Id, task.Title, task.StandardId, schedule.DivisionId, task.SubjectId, MediumId = task.EducationMediumId!.Value };
		// Direct-division publication is a legacy fallback. A saved schedule owns publication when present.
		var legacyHomework = from task in activeHomework
			where !task.DivisionSchedules.Any() && task.DivisionId.HasValue && Enumerable.Contains(divisionIds, task.DivisionId.Value) &&
				(task.IsPublished || task.Status == HomeworkStatus.Published)
			select new { task.Id, task.Title, task.StandardId, DivisionId = task.DivisionId!.Value, task.SubjectId, MediumId = task.EducationMediumId!.Value };
		var homeworkTasks = (await AsyncExecuter.ToListAsync(scheduledHomework.Concat(legacyHomework))).Select(task =>
		{
			var key = (task.StandardId, task.DivisionId, task.SubjectId, task.MediumId);
			var subjectId = reporteePaths.Contains(key) ? task.SubjectId : legacyHomeworkSubjects.GetValueOrDefault(key);
			return new EvaluationTask(task.Id, task.Title, task.StandardId, task.DivisionId, subjectId, task.MediumId, false, false);
		});
		var activeAssignments = AssignmentV2AppService.ApplyAssignmentScope((await assignments.WithDetailsAsync(
			task => task.DivisionSchedules, task => task.AssignmentType)).Where(task => task.TenantId == CurrentTenant.Id &&
			task.Status == AssignmentStatus.Published && (!task.AcademicYearId.HasValue || task.AcademicYearId == yearId) &&
			task.EducationMediumId.HasValue && Enumerable.Contains(standards, task.StandardId) &&
			Enumerable.Contains(subjects, task.SubjectId) && task.DivisionSchedules.Any(schedule =>
				schedule.TenantId == CurrentTenant.Id && schedule.IsPublished && Enumerable.Contains(divisionIds, schedule.DivisionId))), scope);
		var assignmentTasks = (await AsyncExecuter.ToListAsync(activeAssignments))
			.Where(task => AssignmentEvaluationResolver.Resolve(task, task.AssignmentType).IsRequired)
			.SelectMany(task => task.DivisionSchedules.Where(schedule => schedule.TenantId == CurrentTenant.Id &&
				schedule.IsPublished && AssignmentScopePolicy.CanAccessDivision(scope, task, schedule.DivisionId))
				.Select(schedule => new EvaluationTask(task.Id, task.Title, task.StandardId, schedule.DivisionId, task.SubjectId,
					task.EducationMediumId!.Value, true, task.SubmissionType == SubmissionType.NoSubmissionRequired)));
		var tasks = homeworkTasks.Concat(assignmentTasks).Where(task => reporteePaths.Contains(task.Path)).Distinct().ToList();

		var empty = Array.Empty<(EvaluationTask Task, StudentHodPendingTask Pending)>();
		if (tasks.Count == 0) return empty.ToLookup(result => result.Task.Key, result => result.Pending);

		var roster = await AsyncExecuter.ToListAsync((await students.GetQueryableWithoutAutoIncludesAsync()).Where(student =>
			student.TenantId == CurrentTenant.Id && student.Status == StudentLifeCycleStatusEnum.Enrolled &&
			student.DivisionId.HasValue && Enumerable.Contains(divisionIds, student.DivisionId.Value))
			.Select(student => new { student.Id, student.StandardId, student.DivisionId, student.AcademicMediumId }));
		var byDivision = roster.ToLookup(student => (student.StandardId, student.DivisionId, student.AcademicMediumId), student => student.Id);
		var homeworkIds = tasks.Where(task => !task.IsAssignment).Select(task => task.Id).Distinct().ToArray();
		var assignmentIds = tasks.Where(task => task.IsAssignment).Select(task => task.Id).Distinct().ToArray();
		var rows = await AsyncExecuter.ToListAsync((await submissions.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id &&
			Enumerable.Contains(divisionIds, row.DivisionId) &&
			(row.HomeworkAssignmentId.HasValue && Enumerable.Contains(homeworkIds, row.HomeworkAssignmentId.Value) ||
				row.AssignmentId.HasValue && Enumerable.Contains(assignmentIds, row.AssignmentId.Value)))
			.Select(row => new { row.StudentId, row.DivisionId, row.HomeworkAssignmentId, row.AssignmentId,
				row.SubmissionDate, row.CreationTime, row.Status }));
		var byHomework = rows.Where(row => row.HomeworkAssignmentId.HasValue)
			.ToLookup(row => (row.HomeworkAssignmentId!.Value, row.DivisionId));
		var byAssignment = rows.Where(row => row.AssignmentId.HasValue)
			.ToLookup(row => (row.AssignmentId!.Value, row.DivisionId));

		return tasks.Select(task =>
		{
			var children = byDivision[(task.StandardId, task.DivisionId, task.MediumId)].ToHashSet();
			var taskRows = task.IsAssignment ? byAssignment[(task.Id, task.DivisionId)] : byHomework[(task.Id, task.DivisionId)];
			var latest = taskRows.Where(row => children.Contains(row.StudentId)).GroupBy(row => row.StudentId)
				.Select(group => group.OrderByDescending(row => row.SubmissionDate ?? DateTimeOffset.MinValue)
					.ThenByDescending(row => row.CreationTime).First().Status).ToList();
			var count = latest.Count(status => status is SubmissionStatus.Submitted or SubmissionStatus.Late or SubmissionStatus.NeedsReview);
			if (task.PendingWithoutSubmission) count += children.Count - latest.Count;
			return (Task: task, Pending: new StudentHodPendingTask(task.Id, task.Title, task.IsAssignment ? "assignment" : "homework", count));
		}).Where(result => result.Pending.PendingCount > 0).OrderBy(result => result.Pending.Title)
			.ThenBy(result => result.Pending.Id).ToLookup(result => result.Task.Key, result => result.Pending);
	}

	private sealed record ChapterCounts(int Total, int Completed, IReadOnlyList<StudentHodDashboardChapterDto> Behind);

	private sealed record EvaluationTask(Guid Id, string Title, Guid StandardId, Guid DivisionId, Guid SubjectId, Guid MediumId,
		bool IsAssignment, bool PendingWithoutSubmission)
	{
		public (Guid StandardId, Guid DivisionId, Guid SubjectId) Key => (StandardId, DivisionId, SubjectId);
		public (Guid StandardId, Guid DivisionId, Guid SubjectId, Guid MediumId) Path => (StandardId, DivisionId, SubjectId, MediumId);
	}
}
