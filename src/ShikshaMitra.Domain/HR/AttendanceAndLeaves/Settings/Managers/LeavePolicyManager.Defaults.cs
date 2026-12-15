using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Policies;
using Volo.Abp;
using Volo.Abp.Domain.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public partial class LeavePolicyManager
{
	public async Task SetDefaultAsync(LeavePolicy leavePolicy)
	{
		if (leavePolicy.Status != HrPolicyStatus.Active || !leavePolicy.IsActive)
		{
			throw new BusinessException(HRErrorCodes.LeavePolicyInactive);
		}

		await ClearDefaultsAsync(leavePolicy.AcademicYearId, leavePolicy.Id);
		leavePolicy.SetDefault(true);
	}

	private async Task<bool> ResolveDefaultAfterCreateAsync(Guid academicYearId, HrPolicyStatus status, bool requestedDefault)
	{
		if (requestedDefault && status != HrPolicyStatus.Active)
		{
			throw new BusinessException(HRErrorCodes.DefaultPolicyMustBeActive);
		}

		if (status != HrPolicyStatus.Active)
		{
			return false;
		}

		return requestedDefault || !await _leavePolicyRepository.HasActiveDefaultAsync(academicYearId);
	}

	private async Task EnsureDefaultCanChangeAsync(
		LeavePolicy leavePolicy,
		bool isDefaultAfterUpdate,
		HrPolicyStatus statusAfterUpdate)
	{
		if (isDefaultAfterUpdate && statusAfterUpdate != HrPolicyStatus.Active)
		{
			throw new BusinessException(HRErrorCodes.DefaultPolicyMustBeActive);
		}

		if (!leavePolicy.IsDefault || (isDefaultAfterUpdate && statusAfterUpdate == HrPolicyStatus.Active))
		{
			return;
		}

		if (!await _leavePolicyRepository.HasActiveDefaultAsync(leavePolicy.AcademicYearId, leavePolicy.Id))
		{
			throw new BusinessException(HRErrorCodes.DefaultLeavePolicyRequired);
		}
	}

	private async Task ClearDefaultsAsync(Guid academicYearId, Guid? excludeId = null)
	{
		var defaults = await _leavePolicyRepository.GetActiveDefaultsAsync(academicYearId, excludeId);
		foreach (var item in defaults)
		{
			item.SetDefault(false);
			await _leavePolicyRepository.UpdateAsync(item, autoSave: false);
		}
	}
}
