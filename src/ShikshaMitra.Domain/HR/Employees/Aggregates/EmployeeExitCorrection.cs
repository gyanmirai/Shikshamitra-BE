using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees;

/// <summary>A request to change or undo a recorded exit. It takes effect only when a second person approves it.</summary>
public class EmployeeExitCorrection : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	/// <summary>Matches the correction reason kept in the service book.</summary>
	public const int MaxReasonLength = 240;

	public Guid? TenantId { get; private set; }
	public Guid EmployeeId { get; private set; }
	public EmployeeExitCorrectionType Type { get; private set; }
	public DateOnly PreviousLastDay { get; private set; }
	public DateOnly? NewLastDay { get; private set; }
	public string Reason { get; private set; } = null!;
	public EmployeeExitCorrectionStatus Status { get; private set; }
	public Guid RequestedBy { get; private set; }
	public Guid? DecidedBy { get; private set; }
	public DateTime? DecidedAt { get; private set; }
	public string? DecisionRemarks { get; private set; }

	private EmployeeExitCorrection() { }

	/// <param name="newLastDay">The corrected last working day, or null to undo the exit.</param>
	public EmployeeExitCorrection(Guid id, Employee employee, DateOnly? newLastDay, string? reason, Guid requestedBy) : base(id)
	{
		employee.EnsureExitCanBeCorrected();
		if (newLastDay == employee.StatusEffectiveDate)
			throw new BusinessException(HRErrorCodes.ExitCorrectionDateUnchanged);

		TenantId = employee.TenantId;
		EmployeeId = employee.Id;
		Type = newLastDay is null ? EmployeeExitCorrectionType.UndoExit : EmployeeExitCorrectionType.ChangeLastDay;
		PreviousLastDay = employee.StatusEffectiveDate!.Value;
		NewLastDay = newLastDay;
		Reason = Clean(reason) ?? throw new BusinessException(HRErrorCodes.ExitCorrectionReasonRequired);
		Status = EmployeeExitCorrectionStatus.Pending;
		RequestedBy = requestedBy;
	}

	public void Approve(Employee employee, Guid decidedBy, DateTime decidedAt, string? remarks)
	{
		if (decidedBy == RequestedBy)
			throw new BusinessException(HRErrorCodes.ExitCorrectionSecondPersonRequired);
		Decide(EmployeeExitCorrectionStatus.Approved, decidedBy, decidedAt, remarks);
		employee.EnsureExitCanBeCorrected();
		if (employee.Id != EmployeeId || employee.StatusEffectiveDate != PreviousLastDay)
			throw new BusinessException(HRErrorCodes.ExitCorrectionOutdated);

		if (NewLastDay is { } lastDay) employee.CorrectLastDay(lastDay);
		else employee.UndoExit(Reason, new DateTimeOffset(DateTime.SpecifyKind(decidedAt, DateTimeKind.Utc)));
	}

	public void Decline(Guid decidedBy, DateTime decidedAt, string? remarks) =>
		Decide(EmployeeExitCorrectionStatus.Declined, decidedBy, decidedAt, remarks);

	private void Decide(EmployeeExitCorrectionStatus status, Guid decidedBy, DateTime decidedAt, string? remarks)
	{
		if (Status != EmployeeExitCorrectionStatus.Pending)
			throw new BusinessException(HRErrorCodes.ExitCorrectionNotPending);
		DecisionRemarks = Clean(remarks);
		Status = status;
		DecidedBy = decidedBy;
		DecidedAt = decidedAt;
	}

	private static string? Clean(string? text)
	{
		if (string.IsNullOrWhiteSpace(text)) return null;
		text = text.Trim();
		return text.Length <= MaxReasonLength ? text : throw new BusinessException(HRErrorCodes.ExitCorrectionReasonRequired);
	}
}
