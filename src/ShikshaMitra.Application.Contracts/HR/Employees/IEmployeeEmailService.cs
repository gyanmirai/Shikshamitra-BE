using System;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Employees;

public interface IEmployeeEmailService
{
	Task SendWelcomeEmailAsync(string? employeeEmail, string employeeName, EmployeeAccountSetup setup);
}

// Avoid record-generated ToString output for the single-use owner token.
public sealed class EmployeeAccountSetup(Guid userId, Guid? tenantId, string username, string resetToken)
{
	public Guid UserId { get; } = userId;
	public Guid? TenantId { get; } = tenantId;
	public string Username { get; } = username;
	public string ResetToken { get; } = resetToken;
}
