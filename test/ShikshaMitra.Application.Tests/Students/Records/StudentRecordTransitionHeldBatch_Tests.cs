using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Records_held_promotion_resumes_after_the_batch_blocker_is_approved() => RunCertificationScenarioAsync(async () =>
	{
		var policy = StudentRecordsPolicy.Starter();
		policy.Changes["Placement"].Mode = "Direct";
		policy.Transitions.BatchExceptionMode = "HoldAll";
		policy.Transitions.AnnualRenewalMode = "DirectEnrollment";
		var fixture = await TransitionFixtureAsync(policy);
		var target = await NextRecordYearAsync(fixture.Input.AcademicYearId);
		var offering = await WithUnitOfWorkAsync(async () => (await _offeringRepository.GetListAsync(x => x.StandardId == fixture.Student.StandardId)).First());
		var siblingStudent = await CreateExistingStudentAsync(offering, "HeldBatch", "Sibling");
		await GrantCompletedRecordAsync(siblingStudent);
		var today = DateTime.SpecifyKind(AdmissionCycleWindowEvaluator.GetInstitutionDate(DateTime.UtcNow), DateTimeKind.Utc);
		var ids = await WithUnitOfWorkAsync(async () =>
		{
			var requester = Guid.NewGuid();
			(await GetRequiredService<IdentityUserManager>().CreateAsync(new IdentityUser(requester, $"promotion-{requester:N}", $"{requester:N}@example.test", TestTenantId))).Succeeded.ShouldBeTrue();
			var batch = new StudentRecordTransitionBatch(Guid.NewGuid(), TestTenantId, fixture.Input.AcademicYearId,
				$"held-promotions-{Guid.NewGuid():N}", "{}", "[]");
			await GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>().InsertAsync(batch, true);
			var transitions = GetRequiredService<IRepository<StudentRecordTransition, Guid>>();
			var readiness = GetRequiredService<StudentRecordTransitionReadinessService>();
			var rows = new Guid[2];
			var students = new[] { fixture.Student.Id, siblingStudent.Id };
			for (var i = 0; i < students.Length; i++)
			{
				var source = await readiness.GetSourceAsync(students[i], fixture.Input.AcademicYearId);
				var command = new StudentRecordTransitionInput { StudentId = students[i], Outcome = "Promote", EffectiveDate = today,
					Reason = "Reviewed annual promotion", TargetAcademicYearId = target.Year, TargetStandardId = target.Standard,
					TargetDivisionId = target.Division, RollNumber = 4 + i };
				var row = new StudentRecordTransition(Guid.NewGuid(), TestTenantId, batch.Id, students[i], fixture.Input.AcademicYearId,
					source.Enrollment.Id, command.Outcome, command.Reason, today, JsonSerializer.Serialize(command),
					StudentRecordTransitionReadinessService.Capture(source.Student, source.Enrollment), null, policy.ToJson(),
					JsonSerializer.Serialize(policy.Changes["Placement"]), i == 0 ? TestUserId : requester, i);
				if (i == 0) row.Schedule();
				await transitions.InsertAsync(row, true);
				rows[i] = row.Id;
			}
			return rows;
		});
		var application = GetRequiredService<StudentRecordTransitionApplication>();
		await application.ApplyOrScheduleAsync(ids[0]);
		var held = await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<StudentRecordTransition, Guid>>().GetAsync(ids[0]));
		held.Status.ShouldBe("Held"); held.LastError.ShouldBe("Students:Records:BatchHeld");
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.CountAsync(x => x.StudentId == fixture.Student.Id && x.AcademicYearId == target.Year))).ShouldBe(0);
		(await WithUnitOfWorkAsync(() => GetRequiredService<IStudentRecordTransitionDueReader>().GetDueAsync(today, 100))).ShouldNotContain(x => x.Id == ids[0]);
		await application.ApplyOrScheduleAsync(ids[0]);
		(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<StudentRecordTransition, Guid>>().GetAsync(ids[0]))).ConcurrencyStamp.ShouldBe(held.ConcurrencyStamp);

		await WithUnitOfWorkAsync(async () =>
		{
			var transitions = GetRequiredService<IRepository<StudentRecordTransition, Guid>>();
			var blocker = await transitions.GetAsync(ids[1]);
			blocker.Approve(TestUserId);
			await transitions.UpdateAsync(blocker, true);
			await GetRequiredService<IRepository<StudentRecordTransitionEvent, Guid>>().InsertAsync(new(Guid.NewGuid(), TestTenantId, blocker.Id,
				TestUserId, "Approved", blocker.CurrentApprovalStage, "Reviewed batch promotion"), true);
		});
		(await WithUnitOfWorkAsync(() => GetRequiredService<IStudentRecordTransitionDueReader>().GetDueAsync(today, 100))).ShouldContain(x => x.Id == ids[0]);
		await application.ApplyOrScheduleAsync(ids[0]);
		await WithUnitOfWorkAsync(async () =>
		{
			var applied = await GetRequiredService<IRepository<StudentRecordTransition, Guid>>().GetAsync(ids[0]);
			applied.Status.ShouldBe("Applied"); applied.LastError.ShouldBeNull();
			(await GetRequiredService<IRepository<StudentRecordTransition, Guid>>().GetAsync(ids[1])).Status.ShouldBe("Applied");
			(await _studentEnrollmentRepository.GetAsync(x => x.StudentId == fixture.Student.Id && x.AcademicYearId == target.Year)).IsActive.ShouldBeTrue();
			(await _studentEnrollmentRepository.GetAsync(x => x.StudentId == fixture.Student.Id && x.AcademicYearId == fixture.Input.AcademicYearId)).IsActive.ShouldBeFalse();
			(await _studentEnrollmentRepository.GetAsync(x => x.StudentId == siblingStudent.Id && x.AcademicYearId == target.Year)).IsActive.ShouldBeTrue();
			(await GetRequiredService<IRepository<StudentRecordTransitionEvent, Guid>>().CountAsync(x => x.TransitionId == ids[0] && x.Action == "Applied")).ShouldBe(1);
		});
	});
}
