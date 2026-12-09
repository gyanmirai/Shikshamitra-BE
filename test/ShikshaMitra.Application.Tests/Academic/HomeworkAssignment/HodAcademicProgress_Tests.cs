using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.ClassManagement.ChapterProgress;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Dashboard;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public class HodAcademicProgress_Tests : SubjectTeacherReassignmentTestBase
{
	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	public Task CountsMatchChapterProgressAndAssessmentLists(bool isAssignment, bool legacyHomework) => WithUnitOfWorkAsync(async () =>
	{
		using var tenant = Tenant.Change(TenantId);
		using var actor = AsAdmin();
		await SeedAllocationAsync();
		var medium = await GetRequiredService<IRepository<EducationMedium, Guid>>().GetAsync(AcademicMediumId);
		var yearId = (await GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(medium.EducationBoardId)).AcademicYearId;
		var standard = await GetRequiredService<IRepository<Standard, Guid>>().GetAsync(StandardId);
		var otherDivision = await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(
			new Division(Guid.NewGuid(), TenantId, "Other division", StandardId, 35, "OTHER"), autoSave: true);
		var today = DateTime.UtcNow;
		var taskId = Guid.NewGuid();
		var taskSubjectId = legacyHomework ? AssignmentId : SubjectId;
		Guid? unpublishedTaskId = null;
		if (isAssignment)
		{
			var type = await GetRequiredService<AssignmentTypeManager>().CreateAsync(AcademicMediumId, "HOD assignment",
				defaultMarks: 10, defaultEvaluationMethod: EvaluationMethod.Marks);
			var task = new AssignmentEntity(taskId, StandardId, SubjectId, "HOD assignment", "Read chapter", type.Id,
				SubmissionType.NoSubmissionRequired, 10, TenantId, yearId, educationBoardId: medium.EducationBoardId,
				educationMediumId: AcademicMediumId, educationMediumStageId: standard.EducationMediumStageId,
				evaluationRequired: true, evaluationMethod: EvaluationMethod.Marks);
			task.DivisionSchedules.Add(new AssignmentDivisionSchedule(Guid.NewGuid(), taskId, DivisionId, null, today.AddDays(1), TenantId));
			task.DivisionSchedules.Add(new AssignmentDivisionSchedule(Guid.NewGuid(), taskId, otherDivision.Id, null, today.AddDays(1), TenantId));
			task.ChangeStatus(AssignmentStatus.Published);
			task.PublishAll();
			await GetRequiredService<IRepository<AssignmentEntity, Guid>>().InsertAsync(task, autoSave: true);
		}
		else
		{
			var type = await GetRequiredService<HomeworkTypeManager>().CreateAsync(AcademicMediumId, "HOD homework");
			HomeworkAssignmentEntity CreateHomework(Guid id) => new(id, StandardId, taskSubjectId, "HOD homework", "Read chapter", type.Id,
				SubmissionType.OnlineText, TenantId, yearId, educationBoardId: medium.EducationBoardId,
				educationMediumId: AcademicMediumId, educationMediumStageId: standard.EducationMediumStageId);
			var task = CreateHomework(taskId);
			var homeworks = GetRequiredService<IRepository<HomeworkAssignmentEntity, Guid>>();
			if (legacyHomework)
			{
				task.DivisionId = DivisionId;
				task.Publish();
				var future = CreateHomework(Guid.NewGuid());
				future.DivisionId = DivisionId;
				future.Publish();
				future.ChangeStatus(HomeworkStatus.Published);
				future.DivisionSchedules.Add(new HomeworkDivisionSchedule(Guid.NewGuid(), future.Id, DivisionId,
					today.AddDays(1), today.AddDays(2), TenantId));
				await homeworks.InsertAsync(future, autoSave: true);
				unpublishedTaskId = future.Id;
			}
			else
			{
				task.DivisionSchedules.Add(new HomeworkDivisionSchedule(Guid.NewGuid(), taskId, DivisionId, null, today.AddDays(1), TenantId));
				task.DivisionSchedules.Add(new HomeworkDivisionSchedule(Guid.NewGuid(), taskId, otherDivision.Id, null, today.AddDays(1), TenantId));
				task.ChangeStatus(HomeworkStatus.Published);
				task.PublishAll();
			}
			await homeworks.InsertAsync(task, autoSave: true);
		}

		Student Person(string name, Guid divisionId, int roll) => new(Guid.NewGuid(), TenantId, name, null, "Student", yearId,
			medium.EducationBoardId, AcademicMediumId, standard.EducationMediumStageId, StandardId, divisionId,
			grNo: 1000 + roll, rollNo: roll, status: StudentLifeCycleStatusEnum.Enrolled);
		var withSubmission = Person("Submitted", DivisionId, 1);
		var withoutSubmission = Person("No submission", DivisionId, 2);
		var outsideScope = Person("Other division", otherDivision.Id, 3);
		await GetRequiredService<IStudentRepository>().InsertManyAsync([withSubmission, withoutSubmission, outsideScope], autoSave: true);
		var submissions = GetRequiredService<IStudentSubmissionRepository>();
		foreach (var student in new[] { withSubmission, outsideScope })
		{
			var submission = isAssignment
				? new StudentSubmissionEntity(Guid.NewGuid(), taskId, student.Id, student.DivisionId!.Value, today.AddDays(1), TenantId, true)
				: new StudentSubmissionEntity(Guid.NewGuid(), taskId, student.Id, student.DivisionId!.Value, today.AddDays(1), TenantId);
			submission.Status = SubmissionStatus.Submitted;
			submission.SubmissionDate = today;
			await submissions.InsertAsync(submission, autoSave: true);
		}
		if (unpublishedTaskId.HasValue)
		{
			await submissions.InsertAsync(new StudentSubmissionEntity(Guid.NewGuid(), unpublishedTaskId.Value, withSubmission.Id,
				DivisionId, today.AddDays(2), TenantId) { Status = SubmissionStatus.NeedsReview }, autoSave: true);
		}

		var completed = new ChapterProgress(Guid.NewGuid(), ChapterId, DivisionId);
		completed.UpdateProgress(100);
		await GetRequiredService<IRepository<ChapterProgress, Guid>>().InsertAsync(completed, autoSave: true);
		var delayed = new AssignedSubjectChapter(Guid.NewGuid(), AssignmentId, 2, "Delayed chapter", today.AddDays(-10), today.AddDays(-2))
			{ TenantId = TenantId, AssignedSubjectId = AssignmentId };
		await GetRequiredService<IRepository<AssignedSubjectChapter, Guid>>().InsertAsync(delayed, autoSave: true);

		var progress = await GetRequiredService<StudentHodAcademicProgressReader>().ReadAsync(yearId,
			[new StudentHodAcademicPath(StandardId, DivisionId, SubjectId, AcademicMediumId, AssignmentId)],
			canViewProgress: true, canViewEvaluations: true);
		var ownPath = progress.ShouldHaveSingleItem().Value;
		var evaluationTotal = isAssignment
			? (await GetRequiredService<IAssignmentFeedbackAppService>().GetSubmissionsAsync(AcademicMediumId,
				new GetAssignmentSubmissionsFilterDto { AssignmentId = taskId, ClassId = StandardId, DivisionId = DivisionId, SubjectId = SubjectId, Lightweight = true })).Summary.NeedsReview
			: (await GetRequiredService<IHomeworkFeedbackAppService>().GetSubmissionsAsync(AcademicMediumId,
				new GetHomeworkSubmissionsFilterDto { HomeworkId = taskId, ClassId = StandardId, DivisionId = DivisionId, SubjectId = taskSubjectId, Lightweight = true })).Summary.NeedsReview;
		evaluationTotal.ShouldBe(isAssignment ? 2 : 1);
		ownPath.PendingEvaluations.ShouldBe(evaluationTotal);
		ownPath.PendingTasks!.ShouldHaveSingleItem().Id.ShouldBe(taskId);
		ownPath.PendingTasks!.Single().PendingCount.ShouldBe(evaluationTotal);
		var chapterList = await GetRequiredService<IChapterProgressAppService>().GetChapterProgressListAsync(AcademicMediumId, StandardId, DivisionId, SubjectId);
		ownPath.TotalChapters.ShouldBe(chapterList.TotalRecords);
		chapterList.Records.Count(record => record.Status == "Completed").ShouldBe(1);
		chapterList.Records.Count(record => record.Status == "Delayed").ShouldBe(1);
		ownPath.CompletedChapters.ShouldBe(chapterList.Records.Count(record => record.Status == "Completed"));
		ownPath.BehindChapters.ShouldBe(chapterList.Records.Count(record => record.Status == "Delayed"));
	});
}
