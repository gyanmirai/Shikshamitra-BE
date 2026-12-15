using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.Divisions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Activation_preview_uses_current_fee_confirmation_without_rewriting_saved_evidence() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CreateAutomaticRegressionFixtureAsync("PreviewFeeSync");
		var item = await PrepareAutomaticRegressionCaseAsync(fixture, true, "preview-fee-sync");
		var service = GetRequiredService<IStudentOnboardingAppService>();
		await WithUnitOfWorkAsync(async () =>
		{
			var step = await _onboardingStepRepository.GetAsync(item.Steps.Single(s => s.Key == StudentOnboardingStepKeys.FinanceAccountsServices).Id);
			step.Block("Select and confirm a published fee structure in the Fees tab.");
			await _onboardingStepRepository.UpdateAsync(step, true);
		});
		var before = await ReadAutomaticRegressionStepsAsync(item.Id);
		var preview = await service.PreviewActivationAsync(item.Id);
		preview.Status.ShouldBe(StudentOnboardingStatus.ReadyForActivation);
		preview.LastError.ShouldBeNullOrEmpty();
		preview.Steps.Single(s => s.Key == StudentOnboardingStepKeys.FinanceAccountsServices).Status.ShouldBe(StudentOnboardingStepStatus.Completed);
		preview.ConcurrencyStamp.ShouldBe(item.ConcurrencyStamp);
		(await ReadAutomaticRegressionStepsAsync(item.Id)).ShouldBe(before);
		var command = new ActivateStudentOnboardingDto { ConcurrencyStamp = preview.ConcurrencyStamp, IdempotencyKey = "preview-fee-sync-activate" };
		var activated = await service.ActivateAsync(item.Id, command);
		activated.StudentEnrollmentId.ShouldNotBeNull();
		activated.Status.ShouldBe(StudentOnboardingStatus.Completed, activated.LastError);
		(await ReadAutomaticRegressionStepsAsync(item.Id)).Single(s => s.Key == StudentOnboardingStepKeys.FinanceAccountsServices).Status.ShouldBe(StudentOnboardingStepStatus.Completed);
		(await service.ActivateAsync(item.Id, command)).StudentEnrollmentId.ShouldBe(activated.StudentEnrollmentId);
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.CountAsync(e => e.OnboardingCaseId == item.Id))).ShouldBe(1);
	});

	[Fact]
	public Task Activation_preview_recognizes_settled_admission_fees_despite_a_stale_blocked_step() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CreateCollectibleAdmissionAsync("PaidPreviewSync");
		await SaveAutomaticAccessAsync(fixture.YearId, student: false, guardian: false);
		var fees = GetRequiredService<IAdmissionFeeCollectionAppService>();
		var prepared = await fees.PrepareAsync(fixture.Application.Id, new());
		var due = (await AccountDuesAsync(prepared.AccountId!.Value)).Single();
		var payment = await fees.CollectAsync(fixture.Application.Id, AdmissionCashPayment(due, 1000m, "paid-preview-sync"));
		await CompleteCollectibleDecisionAsync(fixture.Application.Id);
		var finalized = await FinalizeAsync(await _applicationAppService.GetAsync(fixture.Application.Id), true, "paid-preview-finalize");
		var service = GetRequiredService<IStudentOnboardingAppService>();
		var division = await WithUnitOfWorkAsync(async () => await GetRequiredService<IRepository<Division, Guid>>().InsertAsync(
			await GetRequiredService<DivisionManager>().CreateAsync(fixture.Offering.StandardId, "PaidPreviewA", 40), true));
		var item = await service.GetAsync(finalized.OnboardingCaseId);
		item = await service.SetPlacementAsync(item.Id, new() { DivisionId = division.Id, ConcurrencyStamp = item.ConcurrencyStamp });
		item = await service.AssignRollNumberAsync(item.Id, new() { RollNumber = 1, RollAssignmentMode = "automatic", ConcurrencyStamp = item.ConcurrencyStamp });
		var series = (await service.GetAvailableIdentifierSeriesAsync(item.Id)).Single();
		item = await service.AssignGrNumberAsync(item.Id, new() { NumberSeriesId = series.Id, ConcurrencyStamp = item.ConcurrencyStamp });
		await WithUnitOfWorkAsync(async () =>
		{
			var step = await _onboardingStepRepository.GetAsync(item.Steps.Single(s => s.Key == StudentOnboardingStepKeys.FinanceAccountsServices).Id);
			step.Block("Select and confirm a published fee structure in the Fees tab.");
			await _onboardingStepRepository.UpdateAsync(step, true);
		});
		var before = await ReadAutomaticRegressionStepsAsync(item.Id);
		var preview = await service.PreviewActivationAsync(item.Id);
		preview.Status.ShouldBe(StudentOnboardingStatus.ReadyForActivation);
		preview.LastError.ShouldBeNullOrEmpty();
		(await ReadAutomaticRegressionStepsAsync(item.Id)).ShouldBe(before);
		var activated = await service.ActivateAsync(item.Id, new() { ConcurrencyStamp = preview.ConcurrencyStamp, IdempotencyKey = "paid-preview-activate" });
		activated.StudentEnrollmentId.ShouldNotBeNull();
		activated.Status.ShouldBe(StudentOnboardingStatus.Completed, activated.LastError);
		var summary = await fees.GetSummaryAsync(fixture.Application.Id);
		summary.IsSettled.ShouldBeTrue();
		summary.ConfirmedPaidAmount.ShouldBe(1000m);
		summary.OutstandingAmount.ShouldBe(0m);
		summary.Receipts.Single().Id.ShouldBe(payment.FeeReceiptId!.Value);
		(await AccountDuesAsync(prepared.AccountId.Value)).Single().Id.ShouldBe(due.Id);
		(await ReadAsync<AdmissionApplication>(fixture.Application.Id)).GetFeeSelection()!.OnboardingConfirmedAt.ShouldBeNull();
	});

	[Fact]
	public Task Activation_preview_treats_legacy_fee_step_as_optional_without_fabricating_confirmation() => RunCertificationScenarioAsync(async () =>
	{
		var (_, item) = await PrepareCurrentCompletionCaseAsync("PreviewMissingFee");
		await WithUnitOfWorkAsync(async () =>
		{
			var step = await _onboardingStepRepository.GetAsync(item.Steps.Single(s => s.Key == StudentOnboardingStepKeys.FinanceAccountsServices).Id);
			step.SetRequired(true);
			step.Complete(TestUserId, DateTime.UtcNow, "Stale fee confirmation.");
			await _onboardingStepRepository.UpdateAsync(step, true);
			var cases = GetRequiredService<IRepository<StudentOnboardingCase, Guid>>();
			var stored = await cases.GetAsync(item.Id);
			stored.MarkReady(DateTime.UtcNow);
			await cases.UpdateAsync(stored, true);
		});
		var service = GetRequiredService<IStudentOnboardingAppService>();
		var before = await ReadAutomaticRegressionStepsAsync(item.Id);
		var preview = await service.PreviewActivationAsync(item.Id);
		preview.Status.ShouldBe(StudentOnboardingStatus.ReadyForActivation);
		preview.LastError.ShouldBeNullOrEmpty();
		preview.FeeStructureConfirmed.ShouldBeFalse();
		preview.Steps.Single(s => s.Key == StudentOnboardingStepKeys.FinanceAccountsServices).Status.ShouldBe(StudentOnboardingStepStatus.NotRequired);
		preview.Steps.Single(s => s.Key == StudentOnboardingStepKeys.FinanceAccountsServices).Required.ShouldBeFalse();
		(await ReadAutomaticRegressionStepsAsync(item.Id)).ShouldBe(before);
		var activated = await service.ActivateAsync(item.Id,
			new() { ConcurrencyStamp = preview.ConcurrencyStamp, IdempotencyKey = "preview-missing-fee" });
		activated.Status.ShouldBe(StudentOnboardingStatus.Completed, activated.LastError);
		activated.FeeStructureConfirmed.ShouldBeFalse();
	});

	[Fact]
	public Task Activation_uses_saved_placement_without_a_live_seat_hold() => RunCertificationScenarioAsync(async () =>
	{
		var (_, item) = await PrepareSeatCapacityCaseAsync();
		item.SeatReservationId.ShouldBeNull();
		await WithUnitOfWorkAsync(async () =>
		{
			var seats = GetRequiredService<IRepository<StudentSeatReservation, Guid>>();
			var now = DateTime.UtcNow;
			var seat = new StudentSeatReservation(Guid.NewGuid(), TestTenantId, item.Id, item.AcademicYearId,
				item.IntendedStandardId, item.DivisionId!.Value, 1, now.AddDays(-3), now.AddDays(-2));
			seat.Expire(now);
			await seats.InsertAsync(seat, true);
			var stored = await _onboardingCaseRepository.GetAsync(item.Id);
			stored.RecordPlacement(item.DivisionId.Value, seat.Id, now);
			await _onboardingCaseRepository.UpdateAsync(stored, true);
		});
		var service = GetRequiredService<IStudentOnboardingAppService>();
		var preview = await service.PreviewActivationAsync(item.Id);
		preview.Status.ShouldBe(StudentOnboardingStatus.ReadyForActivation);
		preview.LastError.ShouldBeNullOrEmpty();
		var activated = await service.ActivateAsync(item.Id,
			new() { ConcurrencyStamp = preview.ConcurrencyStamp, IdempotencyKey = "preview-expired-seat-activate" });
		activated.StudentEnrollmentId.ShouldNotBeNull();
		activated.SeatReservationId.ShouldBeNull();
		activated.DivisionId.ShouldBe(item.DivisionId);
		activated.GrNumber.ShouldBe(item.GrNumber);
		activated.RollNumber.ShouldBe(item.RollNumber);
	});

	[Fact]
	public Task Activation_rechecks_capacity_and_allows_staff_to_select_another_division() => RunCertificationScenarioAsync(async () =>
	{
		var (fixture, item) = await PrepareSeatCapacityCaseAsync();
		var service = GetRequiredService<IStudentOnboardingAppService>();
		var preview = await service.PreviewActivationAsync(item.Id);
		preview.Status.ShouldBe(StudentOnboardingStatus.ReadyForActivation);
		var occupied = fixture.Cases[0].StudentId;
		await WithUnitOfWorkAsync(async () =>
		{
			var divisions = GetRequiredService<IRepository<Division, Guid>>();
			var division = await divisions.GetAsync(item.DivisionId!.Value);
			await GetRequiredService<DivisionManager>().UpdateAsync(division, division.Name, 1);
			await divisions.UpdateAsync(division, true);
			await _studentEnrollmentRepository.InsertAsync(StudentEnrollment.Create(Guid.NewGuid(), TestTenantId,
				occupied, item.AcademicYearId, item.IntendedStandardId, division.Id, 2), true);
		});

		var blocked = await service.PreviewActivationAsync(item.Id);
		blocked.Status.ShouldNotBe(StudentOnboardingStatus.ReadyForActivation);
		blocked.ActivationBlockerCode.ShouldBe(StudentOnboardingErrorCodes.DivisionFull);
		blocked.LastError.ShouldBe($"Division {item.DivisionName} is full. Select another division and try again.");
		var error = await Should.ThrowAsync<BusinessException>(() => service.ActivateAsync(item.Id,
			new() { ConcurrencyStamp = preview.ConcurrencyStamp, IdempotencyKey = "capacity-activate" }));
		error.Code.ShouldBe(StudentOnboardingErrorCodes.DivisionFull);
		error.Data["DivisionName"].ShouldBe(item.DivisionName);
		(await WithUnitOfWorkAsync(() => _studentEnrollmentRepository.CountAsync(e => e.OnboardingCaseId == item.Id))).ShouldBe(0);
		(await service.GetAsync(item.Id)).DivisionId.ShouldBe(item.DivisionId);

		var alternative = await CreateRollPreviewDivisionAsync(item.IntendedStandardId);
		var updated = await service.SetPlacementAsync(item.Id, new()
		{
			DivisionId = alternative.Id,
			ConcurrencyStamp = (await service.GetAsync(item.Id)).ConcurrencyStamp
		});
		updated = await service.AssignRollNumberAsync(item.Id,
			new() { RollNumber = 11, RollAssignmentMode = "manual", ConcurrencyStamp = updated.ConcurrencyStamp });
		preview = await service.PreviewActivationAsync(item.Id);
		preview.Status.ShouldBe(StudentOnboardingStatus.ReadyForActivation);
		var activated = await service.ActivateAsync(item.Id,
			new() { ConcurrencyStamp = preview.ConcurrencyStamp, IdempotencyKey = "capacity-activate" });
		activated.DivisionId.ShouldBe(alternative.Id);
		activated.StudentEnrollmentId.ShouldNotBeNull();
	});

	private async Task<(OnboardingWorklistFixture Fixture, StudentOnboardingCaseDto Item)> PrepareSeatCapacityCaseAsync()
	{
		var fixture = await CreateOnboardingWorklistFixtureAsync();
		var staged = fixture.Cases[3];
		await WithUnitOfWorkAsync(async () =>
		{
			var application = await _applicationRepository.GetAsync(staged.ApplicationId);
			application.Submit();
			application.Approve(TestUserId, "Approved in the capacity fixture.");
			application.FinalizeApprovedAdmission(staged.StudentId, staged.Id, DateTime.UtcNow);
			await _applicationRepository.UpdateAsync(application, true);
			var student = await _studentRepository.GetAsync(staged.StudentId);
			student.AssignGrNumber($"CAP-{Guid.NewGuid():N}");
			await _studentRepository.UpdateAsync(student, true);
		});
		var service = GetRequiredService<IStudentOnboardingAppService>();
		var item = await service.GetAsync(staged.Id);
		item = await service.SetPlacementAsync(item.Id,
			new() { DivisionId = fixture.DivisionA, ConcurrencyStamp = item.ConcurrencyStamp });
		item = await service.AssignRollNumberAsync(item.Id,
			new() { RollNumber = 11, RollAssignmentMode = "manual", ConcurrencyStamp = item.ConcurrencyStamp });
		return (fixture, await service.RefreshReadinessAsync(item.Id, item.ConcurrencyStamp));
	}
}
