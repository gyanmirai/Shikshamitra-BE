using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public class LeaveSettlementPolicyResolver(
	HrPolicyResolver hrPolicyResolver) : ITransientDependency
{
	// HrPolicyResolver caches on the instance. Share it for source, carry and payroll month reads.
	internal IDisposable BeginReadBatch(IEnumerable<Employee> employees) => hrPolicyResolver.BeginReadBatch(employees);

	internal Task<HrResolvedPolicies> ResolvePayrollAsync(Guid employeeId, int year, int month, Guid? academicYearId) =>
		hrPolicyResolver.ResolveAsync(employeeId, PayrollRunRules.GetPayrollPolicyResolutionDate(year, month), academicYearId);

	internal async Task<List<(Employee Employee, LeavePolicy Policy, LeavePolicyRule Rule)>> ResolveDraftSourcesAsync(
		IReadOnlyCollection<Employee> employees,
		AcademicYear sourceYear)
	{
		var sources = new List<(Employee Employee, LeavePolicy Policy, LeavePolicyRule Rule)>();
		foreach (var employee in employees)
		{
			HrResolvedPolicies sourcePolicies;
			try
			{
				sourcePolicies = await hrPolicyResolver.ResolveAsync(employee.Id, sourceYear.EndDate.Date, sourceYear.Id);
			}
			catch (BusinessException ex) when (IsPolicyResolutionSkip(ex))
			{
				continue;
			}

			var sourcePolicy = sourcePolicies.LeavePolicy;
			var sourceRule = sourcePolicy?.Rules.FirstOrDefault(rule =>
				rule.IsActive &&
				rule.PaidType == LeavePaidType.Paid &&
				!rule.IsUnlimited &&
				(rule.CarryForward || rule.Encashable));
			if (sourcePolicy == null || sourceRule == null)
			{
				continue;
			}

			sources.Add((employee, sourcePolicy, sourceRule));
		}

		return sources;
	}

	internal async Task<Guid?> ResolveTargetPaidRuleIdAsync(
		Guid employeeId,
		AcademicYear targetYear,
		List<string> issues)
	{
		try
		{
			var targetPolicies = await hrPolicyResolver.ResolveAsync(employeeId, targetYear.StartDate.Date, targetYear.Id);
			var targetRule = targetPolicies.LeavePolicy?.Rules.FirstOrDefault(rule =>
				rule.IsActive &&
				rule.PaidType == LeavePaidType.Paid &&
				!rule.IsUnlimited);
			if (targetRule == null)
			{
				issues.Add(LeaveYearEndSettlementIssueCodes.MissingTargetPaidRule);
				return null;
			}

			return targetRule.Id;
		}
		catch (BusinessException ex) when (IsPolicyResolutionSkip(ex))
		{
			issues.Add(LeaveYearEndSettlementIssueCodes.MissingTargetPaidRule);
			return null;
		}
	}

	private static bool IsPolicyResolutionSkip(BusinessException ex) =>
		ex.Code is
			HRErrorCodes.DefaultLeavePolicyRequired or
			HRErrorCodes.LeavePolicyNotFound or
			HRErrorCodes.LeavePolicyInactive or
			HRErrorCodes.HrPolicyAssignmentAcademicYearMismatch;
}
