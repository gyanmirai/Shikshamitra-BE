namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public class CreateLeavePolicyDto
{
	public string PolicyName { get; set; } = string.Empty;

	public int MaximumDaysPerYear { get; set; }

	public LeavePaidType PaidType { get; set; }

	public bool CarryForward { get; set; } = false;

	public bool Encashable { get; set; } = false;

	public bool RequiresApproval { get; set; } = true;

	public bool IsDefault { get; set; } = false;

	public string? Description { get; set; }
}
