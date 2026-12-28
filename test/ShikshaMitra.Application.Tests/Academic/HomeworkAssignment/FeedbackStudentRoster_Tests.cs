using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Homework;
using ShikshaMitra.Academic.Reports;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.Divisions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public class FeedbackStudentRoster_Tests : SubjectTeacherReassignmentTestBase
{
	[Fact]
	public Task Homework_feedback_respects_the_submission_division() => WithUnitOfWorkAsync(async () =>
	{
		using var tenant = Tenant.Change(TenantId);
		using var administrator = AsAdmin();
		await SeedAllocationAsync();
		var medium = await GetRequiredService<IRepository<EducationMedium, Guid>>().GetAsync(AcademicMediumId);
		var board = await GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(medium.EducationBoardId);
		var standard = await GetRequiredService<IRepository<Standard, Guid>>().GetAsync(StandardId);
		var otherDivision = await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(
			new Division(Guid.NewGuid(), TenantId, "Other division", StandardId, 30, "OTHER"), autoSave: true);
		var type = await GetRequiredService<HomeworkTypeManager>().CreateAsync(AcademicMediumId, "Scoped homework");
		var homework = new HomeworkAssignmentEntity(Guid.NewGuid(), StandardId, SubjectId, "Reading", "Read chapter", type.Id,
			SubmissionType.OnlineText, TenantId, board.AcademicYearId, educationBoardId: medium.EducationBoardId, educationMediumId: AcademicMediumId);
		var due = DateTime.UtcNow.AddDays(1);
		foreach (var division in new[] { DivisionId, otherDivision.Id })
			homework.DivisionSchedules.Add(new HomeworkDivisionSchedule(Guid.NewGuid(), homework.Id, division, null, due, TenantId));
		homework.ChangeStatus(HomeworkStatus.Published);
		homework.PublishAll();
		await GetRequiredService<IRepository<HomeworkAssignmentEntity, Guid>>().InsertAsync(homework, autoSave: true);

		var student = new Student(Guid.NewGuid(), TenantId, "Student", null, "Test", board.AcademicYearId, medium.EducationBoardId,
			AcademicMediumId, standard.EducationMediumStageId, StandardId, otherDivision.Id, grNo: 1001,
			status: StudentLifeCycleStatusEnum.Enrolled);
		await GetRequiredService<IRepository<Student, Guid>>().InsertAsync(student, autoSave: true);
		var submission = new StudentSubmissionEntity(Guid.NewGuid(), homework.Id, student.Id, otherDivision.Id, due, TenantId)
			{ Status = SubmissionStatus.Submitted, SubmissionDate = DateTime.UtcNow };
		await GetRequiredService<IStudentSubmissionRepository>().InsertAsync(submission, autoSave: true);
		var ownStudent = new Student(Guid.NewGuid(), TenantId, "Own", null, "Student", board.AcademicYearId,
			medium.EducationBoardId, AcademicMediumId, standard.EducationMediumStageId, StandardId, DivisionId,
			grNo: 1002, status: StudentLifeCycleStatusEnum.Enrolled);
		await GetRequiredService<IRepository<Student, Guid>>().InsertAsync(ownStudent, autoSave: true);
		var ownSubmission = new StudentSubmissionEntity(Guid.NewGuid(), homework.Id, ownStudent.Id, DivisionId, due, TenantId)
			{ Status = SubmissionStatus.Submitted, SubmissionDate = DateTime.UtcNow };
		await GetRequiredService<IStudentSubmissionRepository>().InsertAsync(ownSubmission, autoSave: true);
		var rubrics = GetRequiredService<IRubricAssessmentAppService>();
		var rubric = await rubrics.CreateAsync(new CreateUpdateRubricDto
		{
			StandardId = StandardId, SubjectId = SubjectId, HomeworkId = homework.Id,
			Title = "Reading rubric", ScoringModel = RubricScoringModel.PointsBased,
			Criteria = [new() { Title = "Reading", Points = 10, IsRequired = true }]
		});
		await rubrics.PublishAsync(rubric.Id);
		foreach (var row in new[] { submission, ownSubmission })
			await rubrics.UpsertEvaluationAsync(rubric.Id, new UpsertRubricEvaluationDto
			{
				StudentId = row.StudentId, StudentSubmissionId = row.Id,
				Scores = [new() { CriterionId = rubric.Criteria.Single().Id, Marks = 8 }]
			});
		(await rubrics.GetEvaluationsAsync(rubric.Id)).Count.ShouldBe(2);
		var actorId = Guid.NewGuid();
		await GetRequiredService<IIdentityUserRepository>().InsertAsync(
			new IdentityUser(actorId, $"homework-reviewer-{actorId:N}", $"{actorId:N}@example.test", TenantId), autoSave: true);
		await GetRequiredService<IUserScopeAssignmentRepository>().InsertAsync(
			new UserScopeAssignment(Guid.NewGuid(), TenantId, actorId, standardId: StandardId, divisionId: DivisionId), autoSave: true);

		var feedback = GetRequiredService<IHomeworkFeedbackAppService>();
		var review = new GiveFeedbackDto { Status = SubmissionStatus.Reviewed, Feedback = "Well done" };
		using (GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
			[new Claim(AbpClaimTypes.UserId, actorId.ToString())], "Test"))))
		{
			(await rubrics.GetEvaluationsAsync(rubric.Id)).Select(row => row.StudentId).ShouldBe(new[] { ownStudent.Id });
			var filter = new GetHomeworkSubmissionsFilterDto
				{ HomeworkId = homework.Id, ClassId = StandardId, DivisionId = otherDivision.Id, SubjectId = SubjectId };
			(await Should.ThrowAsync<BusinessException>(() => feedback.GetSubmissionsAsync(AcademicMediumId, filter)))
				.Code.ShouldBe(HomeworkAssignmentErrorCodes.AccessDenied);
			(await Should.ThrowAsync<BusinessException>(() => feedback.GiveFeedbackAsync(homework.Id, student.Id, AcademicMediumId, review)))
				.Code.ShouldBe(HomeworkAssignmentErrorCodes.AccessDenied);
			(await Should.ThrowAsync<BusinessException>(() => feedback.UpdateStatusAsync(homework.Id, student.Id, AcademicMediumId,
				new UpdateSubmissionStatusDto { Status = SubmissionStatus.Reviewed }))).Code.ShouldBe(HomeworkAssignmentErrorCodes.AccessDenied);
		}
		(await feedback.GiveFeedbackAsync(homework.Id, student.Id, AcademicMediumId, review)).Data.Feedback.ShouldBe("Well done");
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Feedback_Should_Show_Late_Joiners_Without_Counting_Them_As_Pending(bool assignment)
	{
		await WithUnitOfWorkAsync(async () =>
		{
			using (Tenant.Change(TenantId))
			using (AsAdmin())
			{
				await SeedAllocationAsync();
				var medium = await GetRequiredService<IRepository<EducationMedium, Guid>>().GetAsync(AcademicMediumId);
				var taskId = Guid.NewGuid();
				var assignedAt = DateTime.UtcNow.AddDays(-2);
				if (assignment)
				{
					var type = await GetRequiredService<AssignmentTypeManager>().CreateAsync(AcademicMediumId, "Roster assignment",
						defaultMarks: 10, defaultEvaluationMethod: EvaluationMethod.Marks);
					var task = new AssignmentEntity(taskId, StandardId, SubjectId, "Roster assignment", "Read chapter", type.Id,
						SubmissionType.OnlineText, 10, TenantId, YearId, educationBoardId: medium.EducationBoardId,
						educationMediumId: AcademicMediumId, evaluationRequired: true, evaluationMethod: EvaluationMethod.Marks);
					task.DivisionSchedules.Add(new AssignmentDivisionSchedule(Guid.NewGuid(), taskId, DivisionId,
						assignedAt, DateTime.UtcNow.AddDays(1), TenantId));
					task.DivisionSchedules.Single().Publish(assignedAt);
					await GetRequiredService<IRepository<AssignmentEntity, Guid>>().InsertAsync(task, autoSave: true);
				}
				else
				{
					var type = await GetRequiredService<HomeworkTypeManager>().CreateAsync(AcademicMediumId, "Roster homework");
					var task = new HomeworkAssignmentEntity(taskId, StandardId, SubjectId, "Roster homework", "Read chapter", type.Id,
						SubmissionType.OnlineText, TenantId, YearId, educationBoardId: medium.EducationBoardId,
						educationMediumId: AcademicMediumId);
					task.DivisionSchedules.Add(new HomeworkDivisionSchedule(Guid.NewGuid(), taskId, DivisionId,
						assignedAt, DateTime.UtcNow.AddDays(1), TenantId));
					task.DivisionSchedules.Single().Publish(assignedAt);
					await GetRequiredService<IRepository<HomeworkAssignmentEntity, Guid>>().InsertAsync(task, autoSave: true);
				}

				var students = GetRequiredService<IRepository<Student, Guid>>();
				var board = await GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(medium.EducationBoardId);
				var standard = await GetRequiredService<IRepository<Standard, Guid>>().GetAsync(StandardId);
				var standardStageId = standard.EducationMediumStageId;
				var otherClass = await GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(
					new Standard(Guid.NewGuid(), TenantId, "Other class", 10, standard.EducationMediumStageId, null), autoSave: true);
				var otherDivision = await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(
					new Division(Guid.NewGuid(), TenantId, "Other division", StandardId, 35, "OTHER"), autoSave: true);
				var otherMedium = await GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(
					new EducationMedium(Guid.NewGuid(), TenantId, "Other medium", medium.EducationBoardId), autoSave: true);
				Student Person(string name, int roll, StudentLifeCycleStatusEnum status = StudentLifeCycleStatusEnum.Enrolled,
					Guid? division = null, Guid? tenant = null, Guid? standard = null, Guid? academicMedium = null) =>
					new(Guid.NewGuid(), tenant ?? TenantId, name, null, "Student", board.AcademicYearId, medium.EducationBoardId,
						academicMedium ?? AcademicMediumId, standardStageId, standard ?? StandardId, division ?? DivisionId,
						grNo: 1000 + roll, rollNo: roll, status: status);
				var seeded = Person("Existing", 1, StudentLifeCycleStatusEnum.Admission);
				seeded.ApproveAdmission();
				await students.InsertAsync(seeded, autoSave: true);
				await GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertAsync(
					StudentEnrollment.Create(Guid.NewGuid(), TenantId, seeded.Id, YearId, StandardId, DivisionId,
						admissionEffectiveDate: LearningTaskScheduleTimestamp.ToSchoolDate(assignedAt)), autoSave: true);
				async Task<HomeworkSubmissionsResponseDto> ReadAsync()
				{
					if (!assignment) return await GetRequiredService<IHomeworkFeedbackAppService>().GetSubmissionsAsync(AcademicMediumId,
						new GetHomeworkSubmissionsFilterDto { HomeworkId = taskId, ClassId = StandardId, DivisionId = DivisionId, SubjectId = SubjectId });
					var response = await GetRequiredService<IAssignmentFeedbackAppService>().GetSubmissionsAsync(AcademicMediumId,
						new GetAssignmentSubmissionsFilterDto { AssignmentId = taskId, ClassId = StandardId, DivisionId = DivisionId, SubjectId = SubjectId });
					return new HomeworkSubmissionsResponseDto { Data = response.Data, Summary = response.Summary };
				}
				(await ReadAsync()).Data.Select(row => row.StudentId).ShouldBe(new[] { seeded.Id });
				var admitted = Person("Newly activated", 4);
				admitted.AssignGrNumber("GR-000013", null, "Onboarding identifier allocation");
				admitted.AdmissionApprovalStatus.ShouldBe(StudentEnrollmentApprovalState.Pending);
				await students.InsertAsync(admitted, autoSave: true);
				await GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertAsync(
					StudentEnrollment.Create(Guid.NewGuid(), TenantId, admitted.Id, YearId, StandardId, DivisionId,
						admissionEffectiveDate: DateTime.UtcNow.Date), autoSave: true);
				foreach (var excluded in new[]
				{
					Person("Inactive", 5, StudentLifeCycleStatusEnum.InActive),
					Person("Left", 6, StudentLifeCycleStatusEnum.Left),
					Person("Pending admission", 7, StudentLifeCycleStatusEnum.Admission),
					Person("Other division", 8, division: otherDivision.Id),
					Person("Other class", 9, standard: otherClass.Id),
					Person("Other medium", 10, academicMedium: otherMedium.Id),
					Person("Other tenant", 11, tenant: Guid.NewGuid()),
					Person("Deleted", 12)
				})
				{
					await students.InsertAsync(excluded, autoSave: true);
					if (excluded.FirstName == "Deleted") await students.DeleteAsync(excluded, autoSave: true);
				}
				var result = await ReadAsync();
				result.Data.Select(row => row.StudentId).ShouldBe(new[] { seeded.Id, admitted.Id });
				result.Data[1].GrNumber.ShouldBe("GR-000013");
				result.Data[1].Status.ShouldBe((int)SubmissionStatus.NotSubmitted);
				result.Data[1].IsLateJoiner.ShouldBeTrue();
				result.Data[1].EvaluationStatus.ShouldBe("Not Applicable");
				result.Data[1].EligibilityReason.ShouldBe(LearningTaskEnrollmentEligibility.LateJoinerReason);
				result.Data[0].IsLateJoiner.ShouldBeFalse();
				result.Summary.TotalStudents.ShouldBe(1);
				result.Summary.NotSubmitted.ShouldBe(1);
				var eligibility = GetRequiredService<LearningTaskEnrollmentEligibility>();
				(await Should.ThrowAsync<BusinessException>(() => eligibility.EnsureEligibleAsync(YearId, DivisionId, assignedAt, admitted.Id)))
					.Code.ShouldBe(HomeworkAssignmentErrorCodes.StudentJoinedAfterAssignment);
				var stale = assignment
					? new StudentSubmissionEntity(Guid.NewGuid(), taskId, admitted.Id, DivisionId, DateTime.UtcNow.AddDays(1), TenantId, true)
					: new StudentSubmissionEntity(Guid.NewGuid(), taskId, admitted.Id, DivisionId, DateTime.UtcNow.AddDays(1), TenantId);
				await GetRequiredService<IRepository<StudentSubmissionEntity, Guid>>().InsertAsync(stale, autoSave: true);
				var report = new AcademicReportRequestDto
				{
					ReportType = assignment ? AcademicReportTypes.MissingAssignmentReport : AcademicReportTypes.PendingHomeworkReport,
					Filters = new() { ClassIds = [StandardId], DivisionIds = [DivisionId], StudentIds = [admitted.Id] }
				};
				var generator = GetRequiredService<AcademicReportGenerator>();
				(await generator.GenerateAsync(report, ActorId, TenantId, exportAllRows: false)).Rows.ShouldBeEmpty();
				(await generator.GenerateAsync(report, ActorId, TenantId, exportAllRows: true)).Rows.ShouldBeEmpty();


				var files = new[]
				{
					new Mobile.MobileStoredAttachment(Guid.NewGuid(), "work.jpg", $"files/{TenantId}/first.jpg", "image/jpeg", 120),
					new Mobile.MobileStoredAttachment(Guid.NewGuid(), "answers.pdf", $"files/{TenantId}/second.pdf", "application/pdf", 240)
				};
				var submission = assignment
					? new StudentSubmissionEntity(Guid.NewGuid(), taskId, seeded.Id, DivisionId, DateTime.UtcNow.AddDays(1), TenantId, true)
					: new StudentSubmissionEntity(Guid.NewGuid(), taskId, seeded.Id, DivisionId, DateTime.UtcNow.AddDays(1), TenantId);
				submission.SaveMobileResponse("Completed work", Mobile.MobileAttachmentStore.Serialize(files.ToList()),
					"first.jpg", "work.jpg", false, DateTimeOffset.UtcNow, acknowledged: true);
				await GetRequiredService<IRepository<StudentSubmissionEntity, Guid>>().InsertAsync(submission, autoSave: true);
				var submittedRow = (await ReadAsync()).Data.Single(row => row.StudentId == seeded.Id);
				submittedRow.SubmissionAttachments.Count.ShouldBe(2);
				submittedRow.SubmissionAttachments[1].Name.ShouldBe("answers.pdf");
				submittedRow.SubmissionAttachments[1].Url.ShouldBe("/api/files/second.pdf");
				submittedRow.SubmissionAttachments[1].ContentType.ShouldBe("application/pdf");
				submittedRow.SubmissionAttachments[1].Size.ShouldBe(240);
				(await ReadAsync()).Data.Single(row => row.StudentId == admitted.Id).SubmissionAttachments.ShouldBeEmpty();

				submission.SaveMobileResponse("Legacy response", null, "legacy.pdf", "Original.pdf", false, DateTimeOffset.UtcNow);
				await GetRequiredService<IRepository<StudentSubmissionEntity, Guid>>().UpdateAsync(submission, autoSave: true);
				var legacy = (await ReadAsync()).Data.Single(row => row.StudentId == seeded.Id).SubmissionAttachments.Single();
				legacy.Name.ShouldBe("Original.pdf");
				legacy.Url.ShouldBe("/api/files/legacy.pdf");
				submission.OriginalFileName = null;
				await GetRequiredService<IRepository<StudentSubmissionEntity, Guid>>().UpdateAsync(submission, autoSave: true);
				(await ReadAsync()).Data.Single(row => row.StudentId == seeded.Id).SubmissionAttachments.Single().Name.ShouldBe("legacy.pdf");
			}
		});
	}
}
