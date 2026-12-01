using System;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp;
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
		var listed = (await slots.GetSlotsAsync(new() { Search = "morning" })).Items.Single();
		listed.Id.ShouldBe(template.Id);
		listed.ConcurrencyStamp.ShouldBe(template.ConcurrencyStamp, "the create response supplies the persisted stamp");

		var preview = await slots.PreviewAssignmentAsync(SlotPreview(template.Id, room.Id, date, first.StageId));
		preview.AvailableCount.ShouldBe(2);
		preview.ScheduledStartsAt!.Value.UtcDateTime.Hour.ShouldBe(3);
		preview.ScheduledStartsAt.Value.UtcDateTime.Minute.ShouldBe(30);
		var command = SlotConfirmation(template.Id, room.Id, date, preview);
		var booked = await slots.ConfirmAssignmentAsync(command);
		booked.Session.SlotTemplateId.ShouldBe(template.Id);
		booked.Session.BookedCount.ShouldBe(1);
		booked.Session.RoomReservationId.ShouldNotBeNull();

		var roomConflict = await Should.ThrowAsync<BusinessException>(() =>
			slots.PreviewAssignmentAsync(SlotPreview(conflicting.Id, room.Id, date, second.StageId)));
		roomConflict.Code.ShouldBe(AdmissionAssessmentErrorCodes.InvalidState);
		roomConflict.Data["Reason"].ShouldBeOfType<string>().ShouldContain("Room is reserved");

		var afterBooking = (await slots.GetSlotsAsync(new() { Search = "morning" })).Items.Single();
		afterBooking.ConcurrencyStamp.ShouldBe(template.ConcurrencyStamp, "booking does not modify the reusable template");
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
		afterCancellation.AvailableCount.ShouldBe(2);
		afterCancellation.ScheduledStartsAt.ShouldBe(initial.ScheduledStartsAt);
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
