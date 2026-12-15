using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Academic.Dashboard;

public class AcademicDashboardTeacherAggregation_Tests : LessonPlanProgressTestBase
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Teacher_Summaries_Should_Preserve_Assignment_And_Submission_Status_Behavior(bool hasAssignment)
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using (Tenant.Change(TenantId))
			using (AsLessonPlanOwner())
			{
				await SeedContextAsync();
				await SeedLessonPlanOwnerAsync();
				if (hasAssignment)
				{
					var repository = GetRequiredService<IRepository<AssignedSubject, Guid>>();
					var assigned = await repository.GetAsync(item => item.SubjectId == SubjectId);
					assigned.SetPrimaryTeacher(TeacherEmployeeId);
					await repository.UpdateAsync(assigned, autoSave: true);
				}

				for (var index = 0; index < 3; index++)
				{
					var plan = await InsertPlanAsync();
					plan.Submit();
					await Plans.UpdateAsync(plan, autoSave: true);
				}
				var unrelatedInput = Input();
				unrelatedInput.TeacherId = Guid.NewGuid();
				var unrelatedPlan = await InsertPlanAsync(unrelatedInput);
				unrelatedPlan.Submit();
				await Plans.UpdateAsync(unrelatedPlan, autoSave: true);

				var homeworkType = await GetRequiredService<HomeworkTypeManager>().CreateAsync(
					AcademicMediumId, "Dashboard practice", defaultSubmissionType: SubmissionType.OnlineText,
					defaultMarks: 10, evaluationRequired: true, defaultEvaluationMethod: EvaluationMethod.Marks);
				var homework = new HomeworkAssignmentEntity(Guid.NewGuid(), StandardId, SubjectId,
					"Dashboard homework", "Status aggregation", homeworkType.Id, SubmissionType.OnlineText,
					tenantId: TenantId, educationMediumId: AcademicMediumId);
				await GetRequiredService<IRepository<HomeworkAssignmentEntity, Guid>>().InsertAsync(homework, autoSave: true);
				foreach (var status in new[] { SubmissionStatus.Reviewed, SubmissionStatus.Reviewed,
					SubmissionStatus.Submitted, SubmissionStatus.Late, SubmissionStatus.NeedsReview })
				{
					await InsertSubmissionAsync(homework.Id, DivisionId, status);
				}
				await InsertSubmissionAsync(homework.Id, Guid.NewGuid(), SubmissionStatus.Reviewed);

				var service = GetRequiredService<IAcademicDashboardAppService>();
				var assignments = await service.GetTeacherAssignmentsAsync();
				var assessment = await service.GetTeacherAssessmentAsync();
				var attention = await service.GetTeacherAttentionAsync();
				var overview = await service.GetTeacherOverviewAsync();
				var analytics = await service.GetTeacherAnalyticsAsync();
				var dashboard = await service.GetTeacherDashboardAsync();
				overview.AssignedClassesCount.ShouldBe(dashboard.AssignedClassesCount);
				assignments.AssignedClassesCount.ShouldBe(overview.AssignedClassesCount);
				assignments.PendingHomework.ShouldBe(overview.PendingHomework);
				assessment.PendingEvaluations.ShouldBe(overview.PendingEvaluations);
				attention.StudentsAttentionCount.ShouldBe(overview.StudentsAttentionCount);
				overview.PendingEvaluations.ShouldBe(dashboard.PendingEvaluations);
				overview.ChapterProgressChart.StandardNames.ShouldBeEmpty();
				analytics.ChapterProgressChart.StandardNames.Count.ShouldBe(hasAssignment ? 1 : 0);
				analytics.ChapterProgressChart.StandardNames.ShouldBe(dashboard.ChapterProgressChart.StandardNames);
				dashboard.AssignedClassesCount.ShouldBe(hasAssignment ? 1 : 0);
				dashboard.AssignedSubjectsCount.ShouldBe(hasAssignment ? 1 : 0);
				dashboard.PendingHomework.ShouldBe(hasAssignment ? 1 : 0);
				dashboard.PendingEvaluations.ShouldBe(hasAssignment ? 3 : 0);
				dashboard.HomeworkStatus.Completed.ShouldBe(hasAssignment ? 2 : 0);
				dashboard.HomeworkStatus.Graded.ShouldBe(hasAssignment ? 2 : 0);
				dashboard.HomeworkStatus.Pending.ShouldBe(hasAssignment ? 2 : 0);
				dashboard.EvaluationsRate.ShouldBe(hasAssignment ? 40 : 0);
				dashboard.ChapterProgressChart.StandardNames.Count.ShouldBe(hasAssignment ? 1 : 0);
				dashboard.ActionCenterItems.Single(item => item.Id == "lesson-review").Count.ShouldBe(3);
				dashboard.ReadinessItems.Single(item => item.Key == "lesson-diary-readiness").TotalCount.ShouldBe(3);
			}
		});
	}

	[Fact]
	public async Task Combined_Dashboards_Should_Keep_Recorded_Results_And_Chapter_Progress()
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using var tenant = Tenant.Change(TenantId);
			using var owner = AsLessonPlanOwner();
			await SeedContextAsync();
			await SeedLessonPlanOwnerAsync();
			var assignments = GetRequiredService<IRepository<AssignedSubject, Guid>>();
			var assignment = await assignments.GetAsync(item => item.SubjectId == SubjectId);
			assignment.SetPrimaryTeacher(TeacherEmployeeId);
			await assignments.UpdateAsync(assignment, autoSave: true);
			await GetRequiredService<IRepository<ChapterProgress, Guid>>().InsertAsync(
				new ChapterProgress(ChapterId, DivisionId) { Progress = 37 }, autoSave: true);

			var exam = new Exam(Guid.NewGuid(), Guid.NewGuid(), "Dashboard results", StandardId, TenantId);
			await GetRequiredService<IRepository<Exam, Guid>>().InsertAsync(exam, autoSave: true);
			var header = new ExamResultHeader(Guid.NewGuid(), exam.Id, DivisionId, TeacherUserId, TenantId);
			header.Publish(TeacherUserId);
			await GetRequiredService<IRepository<ExamResultHeader, Guid>>().InsertAsync(header, autoSave: true);
			var standard = await GetRequiredService<IRepository<Standard, Guid>>().GetAsync(StandardId);
			var medium = await GetRequiredService<IRepository<EducationMedium, Guid>>().GetAsync(AcademicMediumId);
			var board = await GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(medium.EducationBoardId);
			var students = GetRequiredService<IRepository<Student, Guid>>();
			foreach (var score in new[] { 85, 70, 50, 49 })
			{
				var student = new Student(Guid.NewGuid(), TenantId, "Learner", null, score.ToString(), board.AcademicYearId,
					board.Id, medium.Id, standard.EducationMediumStageId, StandardId, DivisionId);
				await students.InsertAsync(student, autoSave: true);
				await GetRequiredService<IRepository<ExamResultDetail, Guid>>().InsertAsync(new ExamResultDetail(
					Guid.NewGuid(), header.Id, exam.Id, student.Id, DivisionId, 100, score, score, score >= 50 ? "C" : "F",
					null, null, score >= 50 ? ExamStudentResultStatus.Pass : ExamStudentResultStatus.Fail, TenantId), autoSave: true);
			}

			var service = GetRequiredService<IAcademicDashboardAppService>();
			var teacher = await service.GetTeacherDashboardAsync();
			teacher.StudentsAttention.Single().Name.ShouldBe("Learner 49");
			teacher.PerformanceDistribution.Excellent.ShouldBe(1);
			teacher.PerformanceDistribution.Good.ShouldBe(1);
			teacher.PerformanceDistribution.Average.ShouldBe(1);
			teacher.PerformanceDistribution.NeedsImprovement.ShouldBe(1);
			teacher.ChapterProgressChart.CompletionPercentages.ShouldBe(new[] { 37 });
			var principal = await service.GetPrincipalDashboardAsync();
			principal.TotalStudents.ShouldBe(4);
			principal.SchoolPerformanceIndex.ShouldBe(64);
			principal.SchoolAverageGrade.ShouldBe("B");
			principal.SyllabusProgress.ShouldBe(37);
			principal.ChapterCompletionChart.CompletionPercentages.ShouldBe(new[] { 37 });
			principal.SubjectPassFailChart.PassCounts.ShouldBe(new[] { 3 });
			principal.SubjectPassFailChart.FailCounts.ShouldBe(new[] { 1 });
			principal.TopPerformers[0].Name.ShouldBe("Learner 85");
			principal.BottomPerformers[0].Name.ShouldBe("Learner 49");

			await students.DeleteAsync(student => student.StandardId == StandardId, autoSave: true);
			(await service.GetTeacherAttentionAsync()).StudentsAttentionCount.ShouldBe(1);
			(await service.GetTeacherDashboardAsync()).StudentsAttention.ShouldBeEmpty();
			(await service.GetTeacherOverviewAsync()).Insights.ShouldBeEmpty();

			var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			db.ChangeTracker.Clear();
			(await service.GetTeacherAssignmentsAsync()).AssignedClassesCount.ShouldBe(1);
			(await service.GetTeacherOverviewAsync()).AssignedClassesCount.ShouldBe(0);

			await GetRequiredService<IRepository<EducationMediumStage, Guid>>().DeleteAsync(standard.EducationMediumStageId, autoSave: true);
			db.ChangeTracker.Clear();
			(await service.GetPrincipalAnalyticsAsync()).ChapterCompletionChart.StandardNames.ShouldNotContain(standard.Name);
		});
	}

	private Task<StudentSubmissionEntity> InsertSubmissionAsync(Guid homeworkId, Guid divisionId, SubmissionStatus status) =>
		GetRequiredService<IRepository<StudentSubmissionEntity, Guid>>().InsertAsync(
			new StudentSubmissionEntity(Guid.NewGuid(), homeworkId, Guid.NewGuid(), divisionId,
				DateTime.UtcNow.AddDays(1), TenantId) { Status = status }, autoSave: true);
}
