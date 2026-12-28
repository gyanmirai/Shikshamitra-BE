using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication;

public sealed class FamilyAppointment : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid StudentId { get; private set; }
	public Guid RequesterId { get; private set; }
	public Guid TeacherId { get; private set; }
	public string TeacherName { get; private set; } = string.Empty;
	public string Reason { get; private set; } = string.Empty;
	public DateTimeOffset StartAt { get; private set; }
	public int DurationMinutes { get; private set; }
	public DateTimeOffset CreatedAt { get; private set; }
	public string Status { get; private set; } = "Pending";
	public string? DeclineReason { get; private set; }
	public DateTimeOffset? DecidedAt { get; private set; }
	public DateTimeOffset? CancelledAt { get; private set; }
	private FamilyAppointment() { }

	public FamilyAppointment(Guid id, Guid tenantId, Guid studentId, Guid requesterId,
		Guid teacherId, string teacherName, string reason, DateTimeOffset startAt,
		int durationMinutes, DateTimeOffset now) : base(id)
	{
		TenantId = Check.NotDefaultOrNull<Guid>(tenantId, nameof(tenantId));
		StudentId = Check.NotDefaultOrNull<Guid>(studentId, nameof(studentId));
		RequesterId = Check.NotDefaultOrNull<Guid>(requesterId, nameof(requesterId));
		TeacherId = Check.NotDefaultOrNull<Guid>(teacherId, nameof(teacherId));
		TeacherName = FamilyCommunicationValues.Text(teacherName, 256);
		Reason = FamilyCommunicationValues.Text(reason, 2000);
		if (durationMinutes is < 1 or > 120 || startAt <= now)
			throw new BusinessException(FamilyCommunicationErrorCodes.InvalidAppointment);
		StartAt = startAt.ToUniversalTime();
		DurationMinutes = durationMinutes;
		CreatedAt = now.ToUniversalTime();
	}

	public void Decide(string decision, string? declineReason, DateTimeOffset now) =>
		DecideCore(decision, declineReason, now, false);

	public void DecideWithNote(string decision, string? note, DateTimeOffset now) =>
		DecideCore(decision, note, now, true);

	private void DecideCore(string decision, string? declineReason, DateTimeOffset now, bool allowApprovalNote)
	{
		if (Status != "Pending") throw new BusinessException(FamilyCommunicationErrorCodes.AppointmentFinal);
		var status = FamilyCommunicationValues.Choice(decision, "Approved", "Declined");
		if (status == "Approved" && StartAt <= now)
			throw new BusinessException(FamilyCommunicationErrorCodes.InvalidAppointment);
		if (!allowApprovalNote && status == "Approved" && !string.IsNullOrWhiteSpace(declineReason))
			throw new BusinessException(FamilyCommunicationErrorCodes.InvalidAppointment);
		DeclineReason = string.IsNullOrWhiteSpace(declineReason)
			? null : FamilyCommunicationValues.Text(declineReason, 1000);
		Status = status;
		DecidedAt = now.ToUniversalTime();
	}

	public void Cancel(DateTimeOffset now)
	{
		if (Status != "Pending") throw new BusinessException(FamilyCommunicationErrorCodes.AppointmentFinal);
		Status = "Cancelled";
		CancelledAt = now.ToUniversalTime();
	}
}

