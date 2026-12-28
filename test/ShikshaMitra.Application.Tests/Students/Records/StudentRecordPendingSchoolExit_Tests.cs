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
		var fixture = await TransitionFixtureAsync(policy, officeRequester: true);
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

}
