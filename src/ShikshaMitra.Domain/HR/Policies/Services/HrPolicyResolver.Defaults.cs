using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;
namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyResolver
{
	private async Task<Guid> ResolveAcademicYearIdAsync(DateTime date, CancellationToken cancellationToken)
	{
		var targetDate = date.Date;
		var query = await academicYearRepository.GetQueryableAsync();
		// Match the attendance register when academic years overlap.
		var academicYear = await AsyncExecuter.FirstOrDefaultAsync(query
			.Where(x => x.StartDate <= targetDate && x.EndDate >= targetDate)
			.OrderByDescending(x => x.StartDate).ThenBy(x => x.Id), cancellationToken);

		return academicYear?.Id ?? throw new BusinessException(HRErrorCodes.AcademicYearRequiredForPolicyResolution);
	}

	private async Task<PayrollPolicy> ResolveDefaultPayrollPolicyAsync(Guid academicYearId, CancellationToken cancellationToken)
	{
		var query = await payrollPolicyRepository.GetQueryableAsync();
		var defaults = await AsyncExecuter.ToListAsync(query.Where(x =>
			x.AcademicYearId == academicYearId &&
			x.IsDefault &&
			x.Status == HrPolicyStatus.Active), cancellationToken);

		if (defaults.Count != 1)
		{
			throw new BusinessException(HRErrorCodes.DefaultPayrollPolicyRequired)
				.WithData("defaultCount", defaults.Count);
		}

		return defaults[0];
	}

	private async Task<AttendancePolicy> ResolveDefaultAttendancePolicyAsync(Guid academicYearId, CancellationToken cancellationToken)
	{
		var query = await attendancePolicyRepository.GetQueryableAsync();
		var defaults = await AsyncExecuter.ToListAsync(query.Where(x =>
			x.AcademicYearId == academicYearId &&
			x.IsDefault &&
			x.Status == HrPolicyStatus.Active), cancellationToken);

		if (defaults.Count != 1)
		{
			throw new BusinessException(HRErrorCodes.DefaultAttendancePolicyRequired)
				.WithData("defaultCount", defaults.Count);
		}

		return defaults[0];
	}

	private async Task<LeavePolicy?> ResolveDefaultLeavePolicyAsync(Guid academicYearId, CancellationToken cancellationToken)
	{
		var policies = await leavePolicyRepository.GetListByAcademicYearIdAsync(
			academicYearId,
			includeInactive: false,
			cancellationToken: cancellationToken);
		var defaults = policies
			.Where(x => x.Status == HrPolicyStatus.Active && x.IsActive && x.IsDefault)
			.OrderBy(x => x.PolicyName)
			.ThenBy(x => x.Id)
			.ToList();

		if (defaults.Count != 1)
		{
			throw new BusinessException(HRErrorCodes.DefaultLeavePolicyRequired)
				.WithData("defaultCount", defaults.Count);
		}

		return defaults[0];
	}

	private static void EnsurePolicyUsable(Guid policyAcademicYearId, HrPolicyStatus status, Guid academicYearId, string inactiveErrorCode)
	{
		if (policyAcademicYearId != academicYearId)
		{
			throw new BusinessException(HRErrorCodes.HrPolicyAssignmentAcademicYearMismatch);
		}

		if (status != HrPolicyStatus.Active)
		{
			throw new BusinessException(inactiveErrorCode);
		}
	}

	private static void EnsureWorkCalendarUsable(Guid workCalendarAcademicYearId, HrPolicyStatus status, Guid academicYearId)
	{
		if (workCalendarAcademicYearId != academicYearId)
		{
			throw new BusinessException(HRErrorCodes.HrPolicyInvalidWorkCalendar);
		}

		if (status != HrPolicyStatus.Active)
		{
			throw new BusinessException(HRErrorCodes.WorkCalendarPolicyMustBeActive);
		}
	}

	private static void EnsureLeavePolicyUsable(LeavePolicy? policy, Guid academicYearId)
	{
		if (policy == null)
		{
			throw new BusinessException(HRErrorCodes.DefaultLeavePolicyRequired);
		}

		if (policy.AcademicYearId != academicYearId)
		{
			throw new BusinessException(HRErrorCodes.HrPolicyAssignmentAcademicYearMismatch);
		}

		if (policy.Status != HrPolicyStatus.Active || !policy.IsActive)
		{
			throw new BusinessException(HRErrorCodes.LeavePolicyInactive);
		}
	}
}
