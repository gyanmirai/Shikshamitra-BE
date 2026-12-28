using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAssignmentImpactService
{
	private async Task<List<HrPolicyAssignment>> FindOtherOverridesAsync(
		string action, CreateUpdateHrPolicyAssignmentDto assignment,
		HrPolicyAssignmentTargetType targetType, string targetKey, HrPolicyAssignment? existing)
	{
		if (targetType != HrPolicyAssignmentTargetType.Employee) return [];
		var start = assignment.EffectiveFrom;
		if (action == EmployeeOverrideDisableAction)
			return await overrides.FindActiveAsync(assignment.AcademicYearId, targetKey, start, start);
		if (action == EmployeeOverrideUpsertAction && existing != null)
			return await overrides.FindActiveAsync(assignment.AcademicYearId, targetKey, start, assignment.EffectiveTo, existing.Id);
		return [];
	}

	private async Task AddAssignmentPayrollRiskAsync(
		HrPolicyImpactPreviewDto preview,
		AffectedEmployeePreview affectedEmployees,
		CreateUpdateHrPolicyAssignmentDto assignment, HrPolicyAssignment? existing,
		HrPolicyAssignmentTargetType targetType, string targetKey, List<HrPolicyAssignment> otherOverrides)
	{
		var periods = new List<AssignmentCoverage>();
		var disable = preview.Action == EmployeeOverrideDisableAction;
		// A repair deactivates each competing row in full. A disable only ends future coverage.
		foreach (var row in otherOverrides)
			periods.Add(new(affectedEmployees.PayrollIds,
				disable ? assignment.EffectiveFrom : row.EffectiveFrom, row.EffectiveTo));

		if (disable)
		{
			await payrollRiskReader.FillCoverageRiskAsync(preview, periods);
			return;
		}
		if (existing == null)
		{
			periods.Add(new(affectedEmployees.PayrollIds, assignment.EffectiveFrom, assignment.EffectiveTo, affectedEmployees));
		}
		else
		{
			var sameTarget = existing.TargetType == targetType && existing.TargetKey == targetKey;
			var sameDates = existing.AcademicYearId == assignment.AcademicYearId &&
				existing.EffectiveFrom == assignment.EffectiveFrom && existing.EffectiveTo == assignment.EffectiveTo;
			var previous = sameTarget && (sameDates || targetType == HrPolicyAssignmentTargetType.Employee) ? affectedEmployees :
				await ResolveAffectedEmployeesAsync(existing.TargetType, existing.TargetKey, true,
					existing.AcademicYearId, existing.EffectiveFrom, existing.EffectiveTo);
			var sameRules = preview.Action != "delete" && sameTarget && existing.IsActive && assignment.IsActive &&
				existing.AttendancePolicyId == assignment.AttendancePolicyId &&
				existing.PayrollPolicyId == assignment.PayrollPolicyId && existing.Priority == assignment.Priority;
			// A date-only edit changes the days gained or lost, not the shared interval.
			if (existing.IsActive)
				Add(previous, existing.EffectiveFrom, existing.EffectiveTo, assignment.EffectiveFrom, assignment.EffectiveTo);
			if (assignment.IsActive && preview.Action != "delete")
				Add(affectedEmployees, assignment.EffectiveFrom, assignment.EffectiveTo, existing.EffectiveFrom, existing.EffectiveTo);

			void Add(AffectedEmployeePreview staff, DateTime start, DateTime? end, DateTime otherStart, DateTime? otherEnd)
			{
				var ids = staff.PayrollIds;
				if (!sameRules)
				{
					periods.Add(new(ids, start, end, staff));
					return;
				}
				var last = end?.Date ?? DateTime.MaxValue.Date;
				if (start.Date < otherStart.Date)
					periods.Add(new(ids, start, last < otherStart.Date ? last : otherStart.Date.AddDays(-1), staff));
				if (otherEnd.HasValue && last > otherEnd.Value.Date)
					periods.Add(new(ids, start.Date > otherEnd.Value.Date ? start : otherEnd.Value.Date.AddDays(1), end, staff));
			}
		}

		await payrollRiskReader.FillCoverageRiskAsync(preview, periods);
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
