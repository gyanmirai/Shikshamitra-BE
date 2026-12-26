using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Records_pending_exit_remains_readable_and_cancellable_after_a_legacy_promotion() => RunCertificationScenarioAsync(async () =>
	{
		var policy = StudentRecordsPolicy.Starter(); policy.Changes["Status"].Mode = "Approval";
		var fixture = await TransitionFixtureAsync(policy);
		var exit = (await fixture.Service.SubmitBatchAsync(fixture.Input)).Items.Single();
		exit.Status.ShouldBe("Submitted");
		var target = await NextRecordYearAsync(fixture.Input.AcademicYearId);
		// Recreate already-existing inconsistent data without bypassing the new promotion command in production.
		await WithUnitOfWorkAsync(async () =>
		{
			var student = (await _studentRepository.GetRegistrationAggregateAsync(fixture.Student.Id))!;
			var source = await _studentEnrollmentRepository.GetAsync(x => x.StudentId == student.Id && x.AcademicYearId == fixture.Input.AcademicYearId);
			var standard = await _standardRepository.GetAsync(target.Standard, includeDetails: true);
			var stage = standard.EducationMediumStage; var medium = stage.EducationMedium;
			source.Deactivate(fixture.Input.Items[0].EffectiveDate);
			await _studentEnrollmentRepository.UpdateAsync(source);
			await _studentEnrollmentRepository.InsertAsync(StudentEnrollment.Create(Guid.NewGuid(), TestTenantId, student.Id,
				target.Year, target.Standard, target.Division, 4));
			student.UpdateAcademicPlacement(target.Year, medium.EducationBoardId, medium.Id, stage.Id, target.Standard, target.Division);
			student.AssignRollNo(4);
			await _studentRepository.UpdateAsync(student, true);
		});
		var list = await fixture.Service.GetListAsync(new() { StudentId = fixture.Student.Id });
		var row = list.Items.Single(x => x.Id == exit.Id);
		row.Status.ShouldBe("Submitted"); row.LastError.ShouldBe("Students:Records:InvalidTransitionYear"); row.CanCancel.ShouldBeTrue();
		row.ReadinessIssues.Single().Code.ShouldBe("Students:Records:InvalidTransitionYear");
		var detail = await fixture.Service.GetAsync(exit.Id);
		detail.LastError.ShouldBe(row.LastError); detail.CanCancel.ShouldBeTrue(); detail.CanApply.ShouldBeFalse();
		var summary = await fixture.Service.GetSchoolExitSummaryAsync(fixture.Student.Id, fixture.Input.AcademicYearId);
		summary.CanSubmit.ShouldBeFalse(); summary.Fees.Status.ShouldBe("Unavailable"); summary.Fees.OutstandingAmount.ShouldBeNull();
		summary.PendingTransitions.Single(x => x.Id == exit.Id).CanCancel.ShouldBeTrue();
		var cancelled = await fixture.Service.CancelAsync(exit.Id, new() { ConcurrencyStamp = detail.ConcurrencyStamp, Remarks = "The student already moved to the next year" });
		cancelled.Status.ShouldBe("Cancelled");
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.GetAsync(x => x.StudentId == fixture.Student.Id && x.AcademicYearId == target.Year))).IsActive.ShouldBeTrue();
		using (_currentTenant.Change(Guid.NewGuid())) await Should.ThrowAsync<Exception>(() => fixture.Service.GetAsync(exit.Id));
	});

	[Fact]
	public Task Records_pending_exit_blocks_new_and_scheduled_promotions_until_cancelled() => RunCertificationScenarioAsync(async () =>
	{
		var policy = StudentRecordsPolicy.Starter(); policy.Changes["Status"].Mode = "Approval";
		policy.Changes["Placement"].Mode = "Direct"; policy.Transitions.AnnualRenewalMode = "DirectEnrollment";
		var fixture = await TransitionFixtureAsync(policy);
		var target = await NextRecordYearAsync(fixture.Input.AcademicYearId);
		var command = new StudentRecordTransitionInput { StudentId = fixture.Student.Id, Outcome = "Promote", Reason = "Reviewed promotion",
			EffectiveDate = fixture.Input.Items[0].EffectiveDate, TargetAcademicYearId = target.Year, TargetStandardId = target.Standard, TargetDivisionId = target.Division, RollNumber = 4 };
		var promotion = new StudentRecordTransitionBatchInput { AcademicYearId = fixture.Input.AcademicYearId, IdempotencyKey = Guid.NewGuid().ToString("N"), Items = [command] };
		var scheduled = await WithUnitOfWorkAsync(async () =>
		{
			var source = await GetRequiredService<StudentRecordTransitionReadinessService>().GetSourceAsync(command.StudentId, promotion.AcademicYearId);
			var batch = new StudentRecordTransitionBatch(Guid.NewGuid(), TestTenantId, promotion.AcademicYearId, Guid.NewGuid().ToString("N"), "{}", "[]");
			await GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>().InsertAsync(batch, true);
			var item = new StudentRecordTransition(Guid.NewGuid(), TestTenantId, batch.Id, command.StudentId, promotion.AcademicYearId, source.Enrollment.Id,
				command.Outcome, command.Reason, command.EffectiveDate, JsonSerializer.Serialize(command), StudentRecordTransitionReadinessService.Capture(source.Student, source.Enrollment),
				null, policy.ToJson(), JsonSerializer.Serialize(policy.Changes["Placement"]), TestUserId, 0);
			item.Schedule(); await GetRequiredService<IRepository<StudentRecordTransition, Guid>>().InsertAsync(item, true); return item.Id;
		});
		var refreshedExit = (await fixture.Service.PreviewAsync(fixture.Input)).Items.Single();
		fixture.Input.Items[0].StudentConcurrencyStamp = refreshedExit.StudentConcurrencyStamp;
		fixture.Input.Items[0].EnrollmentConcurrencyStamp = refreshedExit.EnrollmentConcurrencyStamp;
		var exit = (await fixture.Service.SubmitBatchAsync(fixture.Input)).Items.Single(); exit.Status.ShouldBe("Submitted");
		var preview = (await fixture.Service.PreviewAsync(promotion)).Items.Single();
		preview.Ready.ShouldBeFalse(); preview.Issues.ShouldContain(x => x.Code == "Students:Records:ExitAlreadyPending");
		command.StudentConcurrencyStamp = preview.StudentConcurrencyStamp; command.EnrollmentConcurrencyStamp = preview.EnrollmentConcurrencyStamp;
		await Should.ThrowAsync<Volo.Abp.BusinessException>(() => fixture.Service.SubmitBatchAsync(promotion));
		var application = GetRequiredService<StudentRecordTransitionApplication>();
		await application.ApplyOrScheduleAsync(scheduled);
		var blocked = await fixture.Service.GetAsync(scheduled);
		blocked.Status.ShouldBe("Exception"); blocked.LastError.ShouldBe("Students:Records:ExitAlreadyPending");
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.CountAsync(x => x.StudentId == command.StudentId && x.AcademicYearId == target.Year))).ShouldBe(0);
		await fixture.Service.CancelAsync(exit.Id, new() { ConcurrencyStamp = exit.ConcurrencyStamp, Remarks = "Student will continue in the school" });
		await application.ApplyAsRecordedActorAsync(scheduled);
		(await fixture.Service.GetAsync(scheduled)).Status.ShouldBe("Applied");
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.GetAsync(x => x.StudentId == command.StudentId && x.AcademicYearId == target.Year))).IsActive.ShouldBeTrue();
	});

	[Fact]
	public Task Records_pending_exit_blocks_renewal_activation_after_a_promotion_checklist_opens() => RunCertificationScenarioAsync(async () =>
	{
		var policy = StudentRecordsPolicy.Starter(); policy.Changes["Status"].Mode = "Approval";
		policy.Changes["Placement"].Mode = "Direct"; policy.Transitions.AnnualRenewalMode = "ShortChecklist";
		var fixture = await TransitionFixtureAsync(policy);
		var target = await NextRecordYearAsync(fixture.Input.AcademicYearId);
		var command = new StudentRecordTransitionInput { StudentId = fixture.Student.Id, Outcome = "Promote", Reason = "Reviewed promotion",
			EffectiveDate = fixture.Input.Items[0].EffectiveDate, TargetAcademicYearId = target.Year, TargetStandardId = target.Standard, TargetDivisionId = target.Division, RollNumber = 4 };
		var promotion = new StudentRecordTransitionBatchInput { AcademicYearId = fixture.Input.AcademicYearId, IdempotencyKey = Guid.NewGuid().ToString("N"), Items = [command] };
		var preview = (await fixture.Service.PreviewAsync(promotion)).Items.Single(); preview.Ready.ShouldBeTrue();
		command.StudentConcurrencyStamp = preview.StudentConcurrencyStamp; command.EnrollmentConcurrencyStamp = preview.EnrollmentConcurrencyStamp;
		var applied = (await fixture.Service.SubmitBatchAsync(promotion)).Items.Single(); applied.Status.ShouldBe("AwaitingRenewal");
		var refreshedExit = (await fixture.Service.PreviewAsync(fixture.Input)).Items.Single();
		fixture.Input.Items[0].StudentConcurrencyStamp = refreshedExit.StudentConcurrencyStamp; fixture.Input.Items[0].EnrollmentConcurrencyStamp = refreshedExit.EnrollmentConcurrencyStamp;
		var exit = (await fixture.Service.SubmitBatchAsync(fixture.Input)).Items.Single(); exit.Status.ShouldBe("Submitted");
		var renewal = await fixture.Service.GetRenewalAsync(applied.RenewalCaseId!.Value);
		var error = await Should.ThrowAsync<Volo.Abp.BusinessException>(() => fixture.Service.ActivateRenewalAsync(renewal.Id,
			new() { ConcurrencyStamp = renewal.ConcurrencyStamp, Remarks = "Attempt next-year activation" }));
		error.Code.ShouldBe("Students:Records:ExitAlreadyPending");
		(await fixture.Service.GetRenewalAsync(renewal.Id)).Status.ShouldBe("PendingChecklist");
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.CountAsync(x => x.StudentId == command.StudentId && x.AcademicYearId == target.Year))).ShouldBe(0);
	});
}
