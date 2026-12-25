using System;
using ShikshaMitra.Communication;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Communication;

public class FamilyCommunication_Tests
{
	private readonly DateTimeOffset _now = DateTimeOffset.Parse("2026-12-22T12:00:00Z");

	[Fact]
	public void Private_suggestion_retains_owner_but_never_persists_name()
	{
		var owner = Guid.NewGuid();
		var suggestion = new FamilySuggestion(Guid.NewGuid(), Guid.NewGuid(), owner, "Private sender",
			null, null, "School", "Library", "Please extend the hours", "Private", _now);
		Assert.Equal(owner, suggestion.SenderId);
		Assert.Empty(suggestion.SenderName);
		Assert.Equal("Private", suggestion.Visibility);
	}

	[Fact]
	public void Class_suggestion_requires_authorized_class_coordinates()
	{
		Assert.Throws<BusinessException>(() => new FamilySuggestion(Guid.NewGuid(), Guid.NewGuid(),
			Guid.NewGuid(), "Sender", null, null, "Class", "Title", "Body", "Public", _now));
	}

	[Fact]
	public void Decline_reason_is_retained_and_final()
	{
		var appointment = CreateAppointment();
		appointment.Decide("Declined", "Unavailable", _now);
		Assert.Equal("Declined", appointment.Status);
		Assert.Equal("Unavailable", appointment.DeclineReason);
		Assert.Throws<BusinessException>(() => appointment.Cancel(_now));
		Assert.Throws<BusinessException>(() => appointment.Decide("Approved", null, _now));
	}

	[Fact]
	public void Parent_can_cancel_pending_request_but_teacher_cannot_decide_after_cancellation()
	{
		var appointment = CreateAppointment();
		appointment.Cancel(_now);
		Assert.Equal("Cancelled", appointment.Status);
		Assert.Throws<BusinessException>(() => appointment.Decide("Approved", null, _now));
	}

	[Theory]
	[InlineData("Approved")]
	[InlineData("Declined")]
	public void Staff_decision_retains_note_and_is_final(string decision)
	{
		var appointment = CreateAppointment();
		appointment.DecideWithNote(decision, "Meeting note", _now);
		Assert.Equal(decision, appointment.Status);
		Assert.Equal("Meeting note", appointment.DeclineReason);
		Assert.Throws<BusinessException>(() => appointment.DecideWithNote("Approved", null, _now));
	}

	private FamilyAppointment CreateAppointment() =>
		new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
			"Teacher", "Discuss progress", _now.AddDays(1), 20, _now);
}
