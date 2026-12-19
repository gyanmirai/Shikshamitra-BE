using System;

namespace ShikshaMitra.HR.ProfessionalManagement;

public record AppraisalInvitation(Guid EmployeeId, Guid UserId, string Relationship)
{
	public static string Key(Guid? employeeId, Guid userId) => $"{employeeId:N}:{userId:N}";
}
