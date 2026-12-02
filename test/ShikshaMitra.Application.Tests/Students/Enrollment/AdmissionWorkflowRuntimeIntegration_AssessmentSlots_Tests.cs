using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public async Task Reusable_exam_slot_joins_bookings_at_room_capacity_and_blocks_separate_overlap()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var slots = GetRequiredService<IAdmissionAssessmentSlotAppService>();
		var first = await CreateManagedAssessmentApplicationAsync(scheduling: true);
		var second = await CreateManagedAssessmentApplicationAsync(scheduling: true);
		var third = await CreateManagedAssessmentApplicationAsync(scheduling: true);
		var room = await CreateAssessmentPlanningRoomAsync(2);
		var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
		var template = await slots.CreateSlotAsync(new() { Name = "Morning exam", AssessmentType = "exam", StartsAt = "09:00", EndsAt = "10:00" });
		var conflicting = await slots.CreateSlotAsync(new() { Name = "Overlapping exam", AssessmentType = "exam", StartsAt = "09:30", EndsAt = "10:30" });
		(await slots.GetAssignmentOccupancyAsync(SlotPreview(template.Id, room.Id, date, first.StageId))).BookedCount.ShouldBe(0);
		var listed = (await slots.GetSlotsAsync(new() { Search = "morning" })).Items.Single();
		listed.Id.ShouldBe(template.Id);
		listed.ConcurrencyStamp.ShouldBe(template.ConcurrencyStamp, "the create response supplies the persisted stamp");
		listed.CanDelete.ShouldBeTrue();

		var preview = await slots.PreviewAssignmentAsync(SlotPreview(template.Id, room.Id, date, first.StageId));
		preview.AvailableCount.ShouldBe(2);
		preview.ScheduledStartsAt!.Value.UtcDateTime.Hour.ShouldBe(3);
		preview.ScheduledStartsAt.Value.UtcDateTime.Minute.ShouldBe(30);
		var command = SlotConfirmation(template.Id, room.Id, date, preview);
		var booked = await slots.ConfirmAssignmentAsync(command);
		booked.Session.SlotTemplateId.ShouldBe(template.Id);
		booked.Session.BookedCount.ShouldBe(1);
		booked.Session.RoomReservationId.ShouldNotBeNull();
		(await slots.GetAssignmentOccupancyAsync(SlotPreview(template.Id, room.Id, date, second.StageId))).BookedCount.ShouldBe(1);
		(await slots.GetAssignmentOccupancyAsync(SlotPreview(conflicting.Id, room.Id, date, second.StageId))).BookedCount.ShouldBe(0);

		var roomConflict = await Should.ThrowAsync<BusinessException>(() =>
			slots.PreviewAssignmentAsync(SlotPreview(conflicting.Id, room.Id, date, second.StageId)));
		roomConflict.Code.ShouldBe(AdmissionAssessmentErrorCodes.InvalidState);
		roomConflict.Data["Reason"].ShouldBeOfType<string>().ShouldContain("Room is reserved");

		var afterBooking = (await slots.GetSlotsAsync(new() { Search = "morning" })).Items.Single();
		afterBooking.ConcurrencyStamp.ShouldBe(template.ConcurrencyStamp, "booking does not modify the reusable template");
		afterBooking.CanDelete.ShouldBeFalse();
		(await Should.ThrowAsync<BusinessException>(() => slots.DeleteSlotAsync(template.Id, template.ConcurrencyStamp)))
			.Code.ShouldBe(AdmissionAssessmentErrorCodes.SlotInUse);
		var updated = await slots.UpdateSlotAsync(template.Id, new() { Name = template.Name, AssessmentType = template.AssessmentType,
			StartsAt = "11:00", EndsAt = "12:00", ConcurrencyStamp = template.ConcurrencyStamp });
		updated.ConcurrencyStamp.ShouldNotBe(template.ConcurrencyStamp);
		(await slots.ConfirmAssignmentAsync(command)).Session.Id.ShouldBe(booked.Session.Id);
		var join = await slots.PreviewAssignmentAsync(SlotPreview(template.Id, room.Id, date, second.StageId));
		join.AvailableCount.ShouldBe(1);
		join.ScheduledStartsAt.ShouldBe(preview.ScheduledStartsAt);
		var joined = await slots.ConfirmAssignmentAsync(SlotConfirmation(template.Id, room.Id, date, join));
		joined.Session.Id.ShouldBe(booked.Session.Id);
		joined.Session.RoomReservationId.ShouldBe(booked.Session.RoomReservationId);
		joined.Session.BookedCount.ShouldBe(2);
		joined.Session.ScopeDetails.Count.ShouldBe(2);
		(await slots.GetAssignmentOccupancyAsync(SlotPreview(template.Id, room.Id, date, third.StageId))).BookedCount.ShouldBe(2);
		(await slots.GetAssignmentOccupancyAsync(SlotPreview(template.Id, room.Id, date.AddDays(1), third.StageId))).BookedCount.ShouldBe(0);
		var otherRoom = await CreateAssessmentPlanningRoomAsync(2);
		(await slots.GetAssignmentOccupancyAsync(SlotPreview(template.Id, otherRoom.Id, date, third.StageId))).BookedCount.ShouldBe(0);
		(await GetRequiredService<IAdmissionAssessmentAppService>().GetAsync(third.Application.Id, third.StageId)).Attempts.ShouldBeEmpty();

		(await slots.PreviewAssignmentAsync(SlotPreview(template.Id, room.Id, date, third.StageId))).AvailableCount.ShouldBe(0);
		var anotherDate = await slots.PreviewAssignmentAsync(SlotPreview(template.Id, room.Id, date.AddDays(1), third.StageId));
		anotherDate.AvailableCount.ShouldBe(2);
		anotherDate.ScheduledStartsAt!.Value.UtcDateTime.Hour.ShouldBe(5);
	}

	[Fact]
	public async Task Reusable_individual_interview_slot_requires_interviewer_and_uses_distinct_appointments()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var slots = GetRequiredService<IAdmissionAssessmentSlotAppService>();
		var first = await CreateManagedAssessmentApplicationAsync(scheduling: true);
		var second = await CreateManagedAssessmentApplicationAsync(scheduling: true);
		var room = await CreateAssessmentPlanningRoomAsync(1);
		var interviewer = await CreateAssessmentInterviewerAsync();
		var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
		var template = await slots.CreateSlotAsync(new() { Name = "Interviews", AssessmentType = "individualInterview", StartsAt = "10:00", EndsAt = "10:30" });
		var input = SlotPreview(template.Id, room.Id, date, first.StageId, second.StageId);
		await Should.ThrowAsync<BusinessException>(() => slots.PreviewAssignmentAsync(input));
		input.InterviewerId = interviewer.Id;
		var preview = await slots.PreviewAssignmentAsync(input);
		preview.Slots.Count.ShouldBe(2);
		var confirmation = SlotConfirmation(template.Id, room.Id, date, preview);
		confirmation.InterviewerId = interviewer.Id;
		var saved = await slots.ConfirmAssignmentAsync(confirmation);
		saved.BookedCount.ShouldBe(2);
		input.InterviewerId = null;
		(await slots.GetAssignmentOccupancyAsync(input)).BookedCount.ShouldBe(2);
		var assessments = GetRequiredService<IAdmissionAssessmentAppService>();
		var firstTime = (await assessments.GetAsync(first.Application.Id, first.StageId)).Attempts.Single().SlotStartsAt;
		var secondTime = (await assessments.GetAsync(second.Application.Id, second.StageId)).Attempts.Single().SlotStartsAt;
		firstTime.ShouldNotBeNull();
		secondTime.ShouldNotBeNull();
		Math.Abs((firstTime.Value - secondTime.Value).TotalMinutes).ShouldBe(15);
	}

	[Fact]
	public async Task Slot_assignment_rejects_stale_previews_after_reschedule_and_cancellation()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var slots = GetRequiredService<IAdmissionAssessmentSlotAppService>();
		var assessments = GetRequiredService<IAdmissionAssessmentAppService>();
		var first = await CreateManagedAssessmentApplicationAsync(scheduling: true);
		var second = await CreateManagedAssessmentApplicationAsync(scheduling: true);
		var room = await CreateAssessmentPlanningRoomAsync(2);
		var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
		var template = await slots.CreateSlotAsync(new() { Name = "Morning exam", AssessmentType = "exam", StartsAt = "09:00", EndsAt = "10:00" });
		var initial = await slots.PreviewAssignmentAsync(SlotPreview(template.Id, room.Id, date, first.StageId));
		var booked = await slots.ConfirmAssignmentAsync(SlotConfirmation(template.Id, room.Id, date, initial));
		var joining = SlotPreview(template.Id, room.Id, date, second.StageId);
		var beforeReschedule = await slots.PreviewAssignmentAsync(joining);

		booked.Session.StartsAt = booked.Session.StartsAt.AddMinutes(30);
		booked.Session.EndsAt = booked.Session.EndsAt.AddMinutes(30);
		var rescheduled = await assessments.UpdateSessionAsync(booked.Session.Id, booked.Session);
		var stale = await Should.ThrowAsync<BusinessException>(() =>
			slots.ConfirmAssignmentAsync(SlotConfirmation(template.Id, room.Id, date, beforeReschedule)));
		stale.Code.ShouldBe(AdmissionAssessmentErrorCodes.ConcurrencyConflict);
		var afterReschedule = await slots.PreviewAssignmentAsync(joining);
		afterReschedule.ScheduledStartsAt.ShouldBe(rescheduled.StartsAt);

		await assessments.CancelSessionAsync(rescheduled.Id, new()
		{
			ConcurrencyStamp = rescheduled.ConcurrencyStamp,
			CancelPendingBookings = true,
			Notes = "School changed the exam date.",
		});
		var cancelled = await Should.ThrowAsync<BusinessException>(() =>
			slots.ConfirmAssignmentAsync(SlotConfirmation(template.Id, room.Id, date, afterReschedule)));
		cancelled.Code.ShouldBe(AdmissionAssessmentErrorCodes.ConcurrencyConflict);
		(await assessments.GetAsync(first.Application.Id, first.StageId)).Attempts.Single().Status.ShouldBe("cancelled");
		(await assessments.GetAsync(second.Application.Id, second.StageId)).Attempts.ShouldBeEmpty();
		var afterCancellation = await slots.PreviewAssignmentAsync(joining);
		(await slots.GetAssignmentOccupancyAsync(joining)).BookedCount.ShouldBe(0);
		afterCancellation.AvailableCount.ShouldBe(2);
		afterCancellation.ScheduledStartsAt.ShouldBe(initial.ScheduledStartsAt);
		(await slots.GetSlotsAsync(new() { Search = template.Name })).Items.Single().CanDelete.ShouldBeFalse();
		(await Should.ThrowAsync<BusinessException>(() => slots.DeleteSlotAsync(template.Id, template.ConcurrencyStamp)))
			.Code.ShouldBe(AdmissionAssessmentErrorCodes.SlotInUse);

		// Soft-deleted session history still carries a reference to the template.
		await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<AdmissionAssessmentSession, Guid>>().DeleteAsync(rescheduled.Id, autoSave: true));
		(await slots.GetSlotsAsync(new() { Search = template.Name })).Items.Single().CanDelete.ShouldBeFalse();
		(await Should.ThrowAsync<BusinessException>(() => slots.DeleteSlotAsync(template.Id, template.ConcurrencyStamp)))
			.Code.ShouldBe(AdmissionAssessmentErrorCodes.SlotInUse);
	}

	[Fact]
	public async Task Slot_occupancy_requires_selected_applicant_and_all_matching_session_scopes()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var slots = GetRequiredService<IAdmissionAssessmentSlotAppService>();
		var (_, firstOffering, secondOffering) = await CreateSharedSubjectOfferingsAsync();
		var first = await StartFixtureApplicationAsync((await CreateApplicantAsync("Scoped applicant")).Id, firstOffering.Id);
		var second = await StartFixtureApplicationAsync((await CreateApplicantAsync("Other class applicant")).Id, secondOffering.Id);
		var firstStageId = (await _applicationAppService.GetWorkflowAsync(first.Id)).CurrentStageInstanceId!.Value;
		var secondStageId = (await _applicationAppService.GetWorkflowAsync(second.Id)).CurrentStageInstanceId!.Value;
		var room = await CreateAssessmentPlanningRoomAsync(2);
		var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
		var template = await slots.CreateSlotAsync(new() { Name = "Scoped exam", AssessmentType = "exam", StartsAt = "09:00", EndsAt = "10:00" });
		var preview = await slots.PreviewAssignmentAsync(SlotPreview(template.Id, room.Id, date, firstStageId, secondStageId));
		var saved = await slots.ConfirmAssignmentAsync(SlotConfirmation(template.Id, room.Id, date, preview));
		saved.Session.BookedCount.ShouldBe(2);
		var actorId = Guid.NewGuid();
		var actorName = $"assessment-scoped-{actorId:N}";
		await EnsureTestIdentityUserAsync(actorId, actorName);
		var cycle = await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(firstOffering.AdmissionCycleId));
		await _scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: actorId,
			academicYearId: cycle.AcademicYearId, educationBoardId: firstOffering.BoardId, educationMediumId: firstOffering.MediumId,
			educationMediumStageId: firstOffering.StageId, standardId: firstOffering.StandardId), autoSave: true);
		using var scoped = _principalAccessor.Change(new ClaimsPrincipal(new ClaimsIdentity([
			new Claim(AbpClaimTypes.UserId, actorId.ToString()), new Claim(AbpClaimTypes.UserName, actorName)], "Test")));

		(await slots.GetAssignmentOccupancyAsync(SlotPreview(template.Id, room.Id, date.AddDays(1), firstStageId))).BookedCount.ShouldBe(0);
		var excludedApplicant = await Should.ThrowAsync<BusinessException>(() =>
			slots.GetAssignmentOccupancyAsync(SlotPreview(template.Id, room.Id, date.AddDays(1), secondStageId)));
		excludedApplicant.Code.ShouldBe(AdmissionAssessmentErrorCodes.InvalidState);
		var excludedSession = await Should.ThrowAsync<EntityNotFoundException>(() =>
			slots.GetAssignmentOccupancyAsync(SlotPreview(template.Id, room.Id, date, firstStageId)));
		excludedSession.EntityType.ShouldBe(typeof(AdmissionAssessmentSession));
	}

	[Fact]
	public async Task Slot_occupancy_requires_a_slot_and_room_in_the_current_school()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var slots = GetRequiredService<IAdmissionAssessmentSlotAppService>();
		var applicant = await CreateManagedAssessmentApplicationAsync(scheduling: true);
		var room = await CreateAssessmentPlanningRoomAsync(2);
		var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
		var template = await slots.CreateSlotAsync(new() { Name = "School exam", AssessmentType = "exam", StartsAt = "09:00", EndsAt = "10:00" });
		Guid foreignRoomId;
		Guid foreignSlotId;
		var foreignTenantId = Guid.NewGuid();
		using (_currentTenant.Change(foreignTenantId))
		{
			foreignRoomId = (await CreateAssessmentPlanningRoomAsync(2, foreignTenantId)).Id;
			foreignSlotId = (await slots.CreateSlotAsync(new() { Name = "Other school exam", AssessmentType = "exam", StartsAt = "09:00", EndsAt = "10:00" })).Id;
		}

		var invalidRoom = await Should.ThrowAsync<EntityNotFoundException>(() =>
			slots.GetAssignmentOccupancyAsync(SlotPreview(template.Id, foreignRoomId, date, applicant.StageId)));
		invalidRoom.EntityType.ShouldBe(typeof(Room));
		var invalidSlot = await Should.ThrowAsync<EntityNotFoundException>(() =>
			slots.GetAssignmentOccupancyAsync(SlotPreview(foreignSlotId, room.Id, date, applicant.StageId)));
		invalidSlot.EntityType.ShouldBe(typeof(AdmissionAssessmentSlotTemplate));
	}

	[Fact]
	public async Task Unused_reusable_slot_deletion_requires_the_current_stamp_and_invalidates_an_old_assignment_preview()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var slots = GetRequiredService<IAdmissionAssessmentSlotAppService>();
		var assessments = GetRequiredService<IAdmissionAssessmentAppService>();
		var applicant = await CreateManagedAssessmentApplicationAsync(scheduling: true);
		var room = await CreateAssessmentPlanningRoomAsync(2);
		var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
		var template = await slots.CreateSlotAsync(new() { Name = "Unused exam", AssessmentType = "exam", StartsAt = "09:00", EndsAt = "10:00" });
		var edited = await slots.UpdateSlotAsync(template.Id, new() { Name = "Edited exam", AssessmentType = "exam",
			StartsAt = "09:00", EndsAt = "10:00", ConcurrencyStamp = template.ConcurrencyStamp });
		var preview = await slots.PreviewAssignmentAsync(SlotPreview(template.Id, room.Id, date, applicant.StageId));

		await Should.ThrowAsync<AbpDbConcurrencyException>(() => slots.DeleteSlotAsync(template.Id, template.ConcurrencyStamp));
		await Should.ThrowAsync<AbpDbConcurrencyException>(() => slots.DeleteSlotAsync(template.Id, null));
		using (_currentTenant.Change(Guid.NewGuid()))
		{
			(await slots.GetSlotsAsync(new() { Search = edited.Name })).Items.ShouldBeEmpty();
			await Should.ThrowAsync<EntityNotFoundException>(() => slots.DeleteSlotAsync(template.Id, edited.ConcurrencyStamp));
		}
		(await slots.GetSlotsAsync(new() { Search = edited.Name })).Items.Single().CanDelete.ShouldBeTrue();

		await slots.DeleteSlotAsync(template.Id, edited.ConcurrencyStamp);
		(await slots.GetSlotsAsync(new() { Search = edited.Name })).Items.ShouldBeEmpty();
		await Should.ThrowAsync<EntityNotFoundException>(() => slots.ConfirmAssignmentAsync(SlotConfirmation(template.Id, room.Id, date, preview)));
		(await assessments.GetAsync(applicant.Application.Id, applicant.StageId)).Attempts.ShouldBeEmpty();
	}

	[Fact]
	public async Task Reusable_slot_names_are_unique_per_school_for_create_and_rename()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var slots = GetRequiredService<IAdmissionAssessmentSlotAppService>();
		var input = new AdmissionAssessmentSlotInput { Name = "Morning exam", AssessmentType = "exam", StartsAt = "09:00", EndsAt = "10:00" };
		var first = await slots.CreateSlotAsync(input);
		input.Name = "  MORNING EXAM ";
		var duplicate = await Should.ThrowAsync<BusinessException>(() => slots.CreateSlotAsync(input));
		duplicate.Code.ShouldBe(AdmissionAssessmentErrorCodes.SlotNameInUse);

		input.Name = "Afternoon exam";
		var second = await slots.CreateSlotAsync(input);
		var edit = new AdmissionAssessmentSlotInput { Name = " morning exam ", AssessmentType = input.AssessmentType,
			StartsAt = input.StartsAt, EndsAt = input.EndsAt, ConcurrencyStamp = second.ConcurrencyStamp };
		(await Should.ThrowAsync<BusinessException>(() => slots.UpdateSlotAsync(second.Id, edit)))
			.Code.ShouldBe(duplicate.Code);
		(await slots.GetSlotsAsync(new() { Search = "Afternoon" })).Items.Single().Name.ShouldBe("Afternoon exam");

		edit.ConcurrencyStamp = first.ConcurrencyStamp;
		(await slots.UpdateSlotAsync(first.Id, edit)).Name.ShouldBe("morning exam");
		using (_currentTenant.Change(Guid.NewGuid()))
		{
			input.Name = first.Name;
			(await slots.CreateSlotAsync(input)).Name.ShouldBe(first.Name);
		}
	}

	private static AdmissionAssessmentSlotAssignmentPreviewInput SlotPreview(Guid templateId, Guid roomId, DateOnly date, params Guid[] stages) =>
		new() { SlotId = templateId, RoomId = roomId, Date = date, StageInstanceIds = [.. stages] };

	private static AdmissionAssessmentSlotAssignmentConfirmInput SlotConfirmation(Guid templateId, Guid roomId, DateOnly date, AdmissionAssessmentSessionPreviewDto preview) =>
		new()
		{
			SlotId = templateId, RoomId = roomId, Date = date, IdempotencyKey = Guid.NewGuid(),
			PreviewFingerprint = preview.PreviewFingerprint,
			Bookings = preview.ProposedBookings.Select(item => new AdmissionAssessmentSelectedBookingInput
			{
				ApplicationId = item.ApplicationId, StageInstanceId = item.StageInstanceId, ConcurrencyStamp = item.ConcurrencyStamp,
				SlotStartsAt = item.SlotStartsAt,
			}).ToList(),
		};
}
