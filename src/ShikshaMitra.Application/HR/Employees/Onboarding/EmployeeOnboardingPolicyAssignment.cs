using System.Linq;
using System.Threading.Tasks;
using System;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;
using Volo.Abp;

namespace ShikshaMitra.HR.Employees.Onboarding;

public class EmployeeOnboardingPolicyAssignment(
	IAcademicYearRepository academicYearRepository,
	IAsyncQueryableExecuter queries,
	HrPolicyResolver policyResolver,
	EmployeePersonalInfoPolicyOverrideWriter writer,
	IEmployeeRepository employeeRepository) : ITransientDependency
{
	private const string DefaultPolicyAssignmentReason = "Staff onboarding default policy assignment";
	private const string DefaultPolicyConfirmationTokenMarker = "__employee_onboarding_default_policy_assignment__";

	internal async Task EnsureFinalizationPolicyOverrideAsync(CreateEmployeePersonalInfoDto personalInfo, Guid employeeId)
	{
		if (personalInfo.PolicyOverride != null)
		{
			return;
		}

		var dateOfJoining = personalInfo.DateOfJoining.ToDateTime(TimeOnly.MinValue);
		var academicYearQuery = await academicYearRepository.GetQueryableAsync();
		var academicYear = await queries.FirstOrDefaultAsync(academicYearQuery.Where(x =>
			x.StartDate <= dateOfJoining &&
			x.EndDate >= dateOfJoining));

		if (academicYear == null)
		{
			throw new BusinessException(HRErrorCodes.AcademicYearRequiredForPolicyResolution);
		}

		var resolved = await policyResolver.ResolveAsync(
			employeeId,
			dateOfJoining,
			academicYear.Id);
		if (resolved.Assignment != null)
			return;

		var policyOverride = new CreateEmployeePolicyOverrideDto
		{
			AcademicYearId = resolved.AcademicYearId,
			AttendancePolicyId = resolved.AttendancePolicy.Id,
			PayrollPolicyId = resolved.PayrollPolicy.Id,
			LeavePolicyId = resolved.LeavePolicy?.Id
				?? throw new BusinessException(HRErrorCodes.DefaultLeavePolicyRequired),
			EffectiveFrom = dateOfJoining,
			AssignmentReason = DefaultPolicyAssignmentReason,
			ConfirmationToken = DefaultPolicyConfirmationTokenMarker
		};
		await writer.CheckAccessAsync(policyOverride);
		await writer.ApplyAsync(await employeeRepository.GetAsync(employeeId), policyOverride);
	}
}
