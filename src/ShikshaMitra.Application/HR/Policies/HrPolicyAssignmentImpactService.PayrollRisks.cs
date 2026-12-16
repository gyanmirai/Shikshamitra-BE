using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAssignmentImpactService
{
	private async Task AddAssignmentPayrollRiskAsync(
		HrPolicyImpactPreviewDto preview,
		AffectedEmployeePreview affectedEmployees,
		CreateUpdateHrPolicyAssignmentDto assignment)
	{
		if (affectedEmployees.EmployeeIds.Count == 0)
		{
			return;
		}

		await payrollRiskReader.FillAssignmentPayrollRiskAsync(
			preview,
			affectedEmployees.EmployeeIds,
			assignment.EffectiveFrom,
			assignment.EffectiveTo);
	}

	private static bool AssignmentChangeCanAffectPayroll(
		string action,
		HrPolicyAssignment? existing,
		HrPolicyAssignmentTargetType targetType,
		string targetKey,
		CreateUpdateHrPolicyAssignmentDto assignment,
		bool isDelete)
	{
		if (isDelete || existing == null || !IsExistingAssignmentUpdate(action))
		{
			return true;
		}

		return existing.AcademicYearId != assignment.AcademicYearId ||
			   existing.TargetType != targetType ||
			   !string.Equals(existing.TargetKey, targetKey, StringComparison.OrdinalIgnoreCase) ||
			   existing.AttendancePolicyId != assignment.AttendancePolicyId ||
			   existing.PayrollPolicyId != assignment.PayrollPolicyId ||
			   existing.EffectiveFrom.Date != assignment.EffectiveFrom.Date ||
			   existing.EffectiveTo?.Date != assignment.EffectiveTo?.Date ||
			   existing.IsActive != assignment.IsActive ||
			   existing.Priority != assignment.Priority;
	}
}
