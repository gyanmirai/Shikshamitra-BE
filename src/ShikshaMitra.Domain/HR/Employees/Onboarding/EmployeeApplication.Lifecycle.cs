using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.Onboarding;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees.Onboarding;

public partial class EmployeeApplication
{
	public void ChangeStatus(EmployeeApplicationStatus status, string? reason)
	{
		EnsureNotFinalized();
		if (status == EmployeeApplicationStatus.Finalized)
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationInvalidStatusTransition);
		}

		if (!SubmittedAt.HasValue &&
		    status is not EmployeeApplicationStatus.Rejected and not EmployeeApplicationStatus.Withdrawn)
		{
			throw SubmissionRequired();
		}

		if (!EmployeeApplicationStatusTransitions.AllowedNextStatuses(Status).Contains(status))
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationInvalidStatusTransition);
		}

		Status = status;
		StatusReason = reason;
	}

	public void UpdateInternalNotes(string? notes)
	{
		InternalNotes = notes;
	}

	public void MarkFinalized(Guid employeeId, DateTime finalizedAt)
	{
		EnsureNotFinalized();
		if (!SubmittedAt.HasValue)
		{
			throw SubmissionRequired();
		}

		if (Status is EmployeeApplicationStatus.Rejected or EmployeeApplicationStatus.Withdrawn)
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationInvalidStatusTransition);
		}

		FinalizedEmployeeId = employeeId;
		FinalizedAt = finalizedAt;
		Status = EmployeeApplicationStatus.Finalized;
	}

	public void EnsureCanSubmit(DateTime now)
	{
		EnsureNotFinalized();
		if (Status is EmployeeApplicationStatus.Rejected or EmployeeApplicationStatus.Withdrawn)
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationInvalidStatusTransition);
		}

		if (SubmittedAt.HasValue)
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationAlreadySubmitted);
		}

		if (TokenExpiresAt <= now)
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationTokenExpired);
		}
	}

	private void EnsureNotFinalized()
	{
		if (Status == EmployeeApplicationStatus.Finalized || FinalizedEmployeeId.HasValue)
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationAlreadyFinalized);
		}
	}

	private static BusinessException SubmissionRequired() =>
		new(
			HRErrorCodes.EmployeeApplicationSubmissionRequired,
			"The candidate must submit the onboarding application before HR can advance its status.");
}
