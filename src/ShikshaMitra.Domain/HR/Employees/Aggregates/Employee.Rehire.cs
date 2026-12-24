using System;
using System.Net.Mail;
using Volo.Abp;

namespace ShikshaMitra.HR.Employees;

public partial class Employee
{
	public Guid? PreviousEmploymentId { get; private set; }
	public bool HasSubsequentEmployment { get; private set; }
	public bool AwaitingRehireApproval { get; private set; }

	public void ChangeAccountEmail(string email)
	{
		if (HasSubsequentEmployment)
			throw new BusinessException(HRErrorCodes.EmployeeEmploymentHistoryProtected);
		if (string.IsNullOrWhiteSpace(email) || email.Length > 256 ||
			!MailAddress.TryCreate(email, out var address) || address.Address != email || email.Contains('\r') || email.Contains('\n'))
			throw new BusinessException(HRErrorCodes.EmployeeAccountEmailRejected).WithData("field", "Email");
		Email = email;
	}

	public void ReserveRehire(DateOnly joining, DateOnly today, string pan, string aadhaar, DateOnly? birth)
	{
		if (HasSubsequentEmployment || EmployeeStatusType is not (Common.EmployeeStatusType.Left or Common.EmployeeStatusType.Retired)
			|| StatusEffectiveDate == null || TenantId == null)
			throw new BusinessException(HRErrorCodes.EmployeeRehireNotAllowed);
		if (joining <= StatusEffectiveDate || joining > today)
			throw new BusinessException(HRErrorCodes.EmployeeRehireInvalidDate);
		if (string.IsNullOrWhiteSpace(pan) || string.IsNullOrWhiteSpace(aadhaar) ||
			!string.Equals(pan.Trim(), PanNo?.Trim(), StringComparison.OrdinalIgnoreCase) ||
			aadhaar.Trim() != AdharNo?.Trim() || (DateOfBirth.HasValue && birth != DateOfBirth))
			throw new BusinessException(HRErrorCodes.EmployeeRehireIdentityMismatch);
		HasSubsequentEmployment = true;
	}

	public void LinkPreviousEmployment(Guid previousId)
	{
		if (previousId == Guid.Empty || previousId == Id || PreviousEmploymentId.HasValue ||
			EmployeeStatusType != Common.EmployeeStatusType.Inactive)
			throw new BusinessException(HRErrorCodes.EmployeeRehireNotAllowed);
		PreviousEmploymentId = previousId;
		AwaitingRehireApproval = true;
	}

	public void ApproveRehire()
	{
		if (!AwaitingRehireApproval || EmployeeStatusType != Common.EmployeeStatusType.Active)
			throw new BusinessException(HRErrorCodes.EmployeeRehireNotAllowed);
		AwaitingRehireApproval = false;
	}
}
