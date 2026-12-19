using System;

namespace ShikshaMitra.HR.Events;

public class EmployeeCreatedEto
{
	public Guid EmployeeId { get; set; }
	public string EmployeeCode { get; set; } = default!;
	public string FullName { get; set; } = default!;
	public string? Email { get; set; }
	public Guid? TenantId { get; set; }
	public DateTime CreatedAt { get; set; }
}
