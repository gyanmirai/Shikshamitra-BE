using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Homework;
using ShikshaMitra.Academic.Reports;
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
using Xunit;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public class FeedbackStudentRoster_Tests : SubjectTeacherReassignmentTestBase
{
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
					task.DivisionSchedules.Single().Publish();
					task.DivisionSchedules.Single().PublishedAt = assignedAt;
					task.DivisionSchedules.Single().PublishDate = assignedAt;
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
