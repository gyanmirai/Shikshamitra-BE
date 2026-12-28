using System;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public class AssignmentFeedbackMaximum_Tests : SubjectTeacherReassignmentTestBase
{
	[Fact]
	public Task Feedback_Uses_Saved_Maximum_And_Returns_Persisted_Marks() => WithUnitOfWorkAsync(async () =>
	{
		using var tenant = Tenant.Change(TenantId);
		using var administrator = AsAdmin();
		await SeedAllocationAsync();
		var medium = await GetRequiredService<IRepository<EducationMedium, Guid>>().GetAsync(AcademicMediumId);
		var board = await GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(medium.EducationBoardId);
		var standard = await GetRequiredService<IRepository<Standard, Guid>>().GetAsync(StandardId);
		var type = await GetRequiredService<AssignmentTypeManager>().CreateAsync(AcademicMediumId, "Marks assignment",
			defaultMarks: 10, defaultEvaluationMethod: EvaluationMethod.Marks);
		var task = new AssignmentEntity(Guid.NewGuid(), StandardId, SubjectId, "Algebra", "Assignment", type.Id,
			SubmissionType.OnlineText, 10, TenantId, board.AcademicYearId, educationBoardId: medium.EducationBoardId,
			educationMediumId: AcademicMediumId, evaluationRequired: true, evaluationMethod: EvaluationMethod.Marks);
		var due = DateTime.UtcNow.AddDays(1);
		task.AddDivisionSchedule(new AssignmentDivisionSchedule(Guid.NewGuid(), task.Id, DivisionId, null, due, TenantId));
		task.ChangeStatus(AssignmentStatus.Published);
		task.PublishAll();
		await GetRequiredService<IRepository<AssignmentEntity, Guid>>().InsertAsync(task, autoSave: true);
		var student = new Student(Guid.NewGuid(), TenantId, "Algebra", null, "Student", board.AcademicYearId, medium.EducationBoardId,
			AcademicMediumId, standard.EducationMediumStageId, StandardId, DivisionId, grNo: 1003,
			status: StudentLifeCycleStatusEnum.Enrolled);
		await GetRequiredService<IRepository<Student, Guid>>().InsertAsync(student, autoSave: true);
		var submissions = GetRequiredService<IStudentSubmissionRepository>();
		var submission = new StudentSubmissionEntity(Guid.NewGuid(), task.Id, student.Id, DivisionId, due, TenantId, true)
			{ Status = SubmissionStatus.Submitted, SubmissionDate = DateTime.UtcNow };
		await submissions.InsertAsync(submission, autoSave: true);
		var feedback = GetRequiredService<IAssignmentFeedbackAppService>();
		Task<FeedbackResponseDto> Grade(decimal marks, decimal? suppliedMaximum) => feedback.GiveFeedbackAsync(task.Id,
			student.Id, AcademicMediumId, new GiveFeedbackDto
			{ Marks = marks, TotalMarks = suppliedMaximum, Feedback = "Reviewed", Status = SubmissionStatus.Reviewed });
		(await Should.ThrowAsync<BusinessException>(() => Grade(11, 100))).Code.ShouldBe("ShikshaMitra.Homework:InvalidMarks");
		var grade = (await Grade(8, 100)).Data;
		grade.Marks.ShouldBe(8);
		grade.TotalMarks.ShouldBe(10);
		(await Grade(7, null)).Data.TotalMarks.ShouldBe(10);
		(await submissions.GetAsync(submission.Id)).TotalMarks.ShouldBe(10);
	});
}
