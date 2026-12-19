using System;

namespace ShikshaMitra.HR.Events;

public class EmployeeStatusChangedEto
{
	public Guid EmployeeId { get; set; }
	public string? PreviousStatus { get; set; }
	public string CurrentStatus { get; set; } = default!;
	public string? ChangeReason { get; set; }
	public DateOnly? EffectiveDate { get; set; }
	public Guid? TenantId { get; set; }
	public DateTime ChangedAt { get; set; }
}
