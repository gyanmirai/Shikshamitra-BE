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
	private async Task<Guid> ResolveAcademicYearIdAsync(DateTime targetDate, bool attendancePage, CancellationToken cancellationToken)
	{
		var query = await academicYearRepository.GetQueryableAsync();
		// Match the attendance register when academic years overlap.
		var years = query
			.Where(x => x.StartDate <= targetDate && x.EndDate >= targetDate)
			.OrderByDescending(x => x.StartDate).ThenBy(x => x.Id).Select(x => x.Id);
		var year = attendancePage
			? await assignmentResolver.ReadPageYearAsync(years, targetDate, cancellationToken)
			: await AsyncExecuter.FirstOrDefaultAsync(years.Select(id => (Guid?)id), cancellationToken);

		return year ?? throw new BusinessException(HRErrorCodes.AcademicYearRequiredForPolicyResolution);
	}

	private async Task LoadPageDefaultsAsync(Guid year, CancellationToken cancellationToken)
	{
		if (readBatch == null || readBatch.ContainsKey($"default-payroll:{year}")) return;

		var payroll = await DefaultPayrollQueryAsync(year);
		var attendance = await DefaultAttendanceQueryAsync(year);
		var calendars = await workCalendarPolicyRepository.GetQueryableAsync();
		// Keep missing calendars visible so a broken reference cannot hide duplicate defaults.
		var rows = await AsyncExecuter.ToListAsync((
			from payrollPolicy in payroll
			join attendancePolicy in attendance on payrollPolicy.AcademicYearId equals attendancePolicy.AcademicYearId
			join payrollCalendar in calendars on payrollPolicy.WorkCalendarPolicyId equals payrollCalendar.Id into payrollCalendars
			from payrollCalendar in payrollCalendars.DefaultIfEmpty()
			join attendanceCalendar in calendars on attendancePolicy.WorkCalendarPolicyId equals attendanceCalendar.Id into attendanceCalendars
			from attendanceCalendar in attendanceCalendars.DefaultIfEmpty()
			orderby payrollPolicy.Id, attendancePolicy.Id
			select new { Payroll = payrollPolicy, Attendance = attendancePolicy, PayrollCalendar = payrollCalendar, AttendanceCalendar = attendanceCalendar })
			.Take(2), cancellationToken);

		// Any ambiguity or missing row falls back to the normal reads and their precise errors and counts.
		if (rows.Count != 1) return;
		var row = rows[0];
		if (row.PayrollCalendar == null || row.AttendanceCalendar == null) return;
		readBatch.TryAdd($"default-payroll:{year}", row.Payroll);
		readBatch.TryAdd($"default-attendance:{year}", row.Attendance);
		readBatch.TryAdd($"calendar:{row.PayrollCalendar.Id}", row.PayrollCalendar);
		readBatch.TryAdd($"calendar:{row.AttendanceCalendar.Id}", row.AttendanceCalendar);
	}

	private async Task<IQueryable<PayrollPolicy>> DefaultPayrollQueryAsync(Guid year) =>
		(await payrollPolicyRepository.GetQueryableAsync())
			.Where(x => x.AcademicYearId == year && x.IsDefault && x.Status == HrPolicyStatus.Active);

	private async Task<IQueryable<AttendancePolicy>> DefaultAttendanceQueryAsync(Guid year) =>
		(await attendancePolicyRepository.GetQueryableAsync())
			.Where(x => x.AcademicYearId == year && x.IsDefault && x.Status == HrPolicyStatus.Active);

	private async Task<PayrollPolicy> ResolveDefaultPayrollPolicyAsync(Guid academicYearId, CancellationToken cancellationToken)
	{
		var defaults = await AsyncExecuter.ToListAsync(await DefaultPayrollQueryAsync(academicYearId), cancellationToken);

		if (defaults.Count != 1)
		{
			throw new BusinessException(HRErrorCodes.DefaultPayrollPolicyRequired)
				.WithData("defaultCount", defaults.Count);
		}

		return defaults[0];
	}

	private async Task<AttendancePolicy> ResolveDefaultAttendancePolicyAsync(Guid academicYearId, CancellationToken cancellationToken)
	{
		var defaults = await AsyncExecuter.ToListAsync(await DefaultAttendanceQueryAsync(academicYearId), cancellationToken);

		if (defaults.Count != 1)
		{
			throw new BusinessException(HRErrorCodes.DefaultAttendancePolicyRequired)
				.WithData("defaultCount", defaults.Count);
		}

		return defaults[0];
	}

	private async Task<LeavePolicy?> ResolveDefaultLeavePolicyAsync(Guid academicYearId, CancellationToken cancellationToken)
	{
		var defaults = await leavePolicyRepository.GetActiveDefaultsAsync(academicYearId,
			includeRules: true, cancellationToken: cancellationToken);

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
