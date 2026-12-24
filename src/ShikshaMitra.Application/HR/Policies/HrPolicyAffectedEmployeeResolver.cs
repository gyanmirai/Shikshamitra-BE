using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.AcademicYears;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Threading;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Policies;

internal sealed record HrEffectiveImpact(
	List<Employee> Sample, List<HrPolicyAssignmentWindow> Windows, Guid? ReplacedId, bool ChangesRules, bool InitialDefaultOnly);

[RemoteService(false)]
public class HrPolicyAffectedEmployeeResolver(
	IRepository<Employee, Guid> employeeRepository,
	IRepository<AcademicYear, Guid> years,
	HrPolicyAssignmentResolver assignments,
	HrEmployeeScopeQueryService employeeScopes,
	HrUserScopeAccessService scopes,
	IPermissionChecker permissions,
	ICancellationTokenProvider cancellation,
	HrPolicyDefaultReplacementWarningService defaultsReader) : ApplicationService, ITransientDependency
{
	internal async Task<HrEffectiveImpact> ResolveAsync(
		HrPolicyImpactPreviewDto preview, HrPolicyImpactPreviewRequestDto input, WorkCalendarPolicyReferences calendars)
	{
		var year = await years.GetAsync(preview.AcademicYearId);
		var defaults = await defaultsReader.ReadAsync(preview, input);
		var changesRules = preview.PolicyId.HasValue && preview.Action != "set-default" &&
			(preview.RuleDifferencesStatus != "calculated" || preview.RuleDifferences.Any(x => x.Field != "isDefault"));
		var from = year.StartDate.Date;
		var to = year.EndDate.Date;
		var windows = new List<HrPolicyAssignmentWindow>();
		var initialDefaultOnly = defaults.FirstDefault && !changesRules;
		var changesFallback = defaults.FirstDefault || defaults.ReplacedId.HasValue;
		if (changesRules || changesFallback)
		{
			var tenant = CurrentTenant.Id;
			var query = (await employeeRepository.GetQueryableAsync()).Where(x => x.TenantId == tenant)
				.ApplyPayrollMonthEligibility(DateOnly.FromDateTime(from), DateOnly.FromDateTime(to));
			if (await AsyncExecuter.CountAsync(query) > 500000)
				throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);

			var employees = await AsyncExecuter.ToListAsync(query.OrderBy(x => x.Id)
				.Select(x => new HrPolicyImpactEmployee(x.Id, x.EmployeeCode, x.FirstName, x.LastName,
					x.RoleId, x.Department, x.EmployeeGroup, x.GenderType, x.DateOfJoining, x.CreationTime,
					x.EmployeeStatusType, x.StatusEffectiveDate)));
			var periods = await assignments.ResolveWindowsAsync(employees, year.Id, from, to, cancellation.Token);
			windows = periods.Where(period =>
				(period.Winner == null && changesFallback) ||
				(changesRules && UsesPolicy(preview, period.Winner, defaults, calendars))).ToList();
		}

		var ids = windows.Select(x => x.EmployeeId).Distinct().ToList();
		preview.AffectedEmployeeCount = ids.Count;
		var (_, sample) = await ReadVisibleAsync(ids, year.Id);
		preview.AssessmentFingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Tenant = CurrentTenant.Id, Actor = CurrentUser.Id, from, to, defaults, preview.CurrentVersion,
			input.PayrollPolicy, input.AttendancePolicy, input.WorkCalendarPolicy,
			Windows = windows.Select(x => new { x.EmployeeId, x.From, x.To, Id = x.Winner?.Id, Stamp = x.Winner?.ConcurrencyStamp })
		})));

		if (ids.Count > 0)
		{
			var message = initialDefaultOnly
				? $"The first school default covers {ids.Count} staff with unassigned dates from {from:yyyy-MM-dd} to {to:yyyy-MM-dd}."
				: $"Coverage spans {from:yyyy-MM-dd} to {to:yyyy-MM-dd}. Each staff member is counted once across effective assignments and school defaults.";
			if (sample.Count < ids.Count)
				message += $" Showing {sample.Count} staff in your scope (up to 100).";
			preview.ResolutionSummary ??= message;
		}
		return new(sample, windows, defaults.ReplacedId, changesRules, initialDefaultOnly);
	}

	private static bool UsesPolicy(HrPolicyImpactPreviewDto preview, HrPolicyAssignment? winner,
		HrPolicyDefaults defaults, WorkCalendarPolicyReferences calendars)
	{
		var payroll = winner?.PayrollPolicyId ?? defaults.PayrollId;
		var attendance = winner?.AttendancePolicyId ?? defaults.AttendanceId;
		return preview.PolicyType switch
		{
			"payroll" => preview.PolicyId == payroll,
			"attendance" => preview.PolicyId == attendance,
			"work_calendar" => (payroll.HasValue && calendars.PayrollPolicyIds.Contains(payroll.Value)) ||
				(attendance.HasValue && calendars.AttendancePolicyIds.Contains(attendance.Value)),
			_ => false
		};
	}

	internal async Task<(IQueryable<Employee>? Visible, List<Employee> Sample)> ReadVisibleAsync(List<Guid> ids, Guid year)
	{
		if (ids.Count == 0 || !CurrentUser.Id.HasValue ||
			!await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View))
			return (null, []);
		var scope = await scopes.GetUserScopeAsync(CurrentUser.Id.Value);
		if (!HrUserScopeAccess.HasHrWideAccess(scope) && !HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope))
			return (null, []);
		var query = await employeeScopes.BuildScopedEmployeeQueryAsync(scope, new()
		{
			AcademicYearId = year, IncludeUnassignedEmployeesWhenAcademicYearScoped = true
		});
		var visible = query.Where(x => ids.Contains(x.Id)).OrderBy(x => x.Id);
		return (visible, await AsyncExecuter.ToListAsync(visible.Take(100)));
	}
}
