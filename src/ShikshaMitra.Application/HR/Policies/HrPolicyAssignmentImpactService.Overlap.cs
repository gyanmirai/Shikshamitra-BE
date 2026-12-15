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
	public Task EnsureNoOverlapAsync(
		HrPolicyAssignmentTargetType targetType,
		string targetKey,
		Guid academicYearId,
		DateTime effectiveFrom,
		DateTime? effectiveTo,
		Guid? excludeId,
		bool isActive) =>
		overlapChecker.EnsureNoOverlapAsync(targetType, targetKey, academicYearId, effectiveFrom, effectiveTo, excludeId, isActive);

	private async Task AddOverlapWarningAsync(
		HrPolicyImpactPreviewDto preview,
		string action,
		HrPolicyAssignmentTargetType targetType,
		string targetKey,
		CreateUpdateHrPolicyAssignmentDto assignment,
		Guid? assignmentId)
	{
		try
		{
			await EnsureNoOverlapAsync(
				targetType,
				targetKey,
				assignment.AcademicYearId,
				assignment.EffectiveFrom,
				assignment.EffectiveTo,
				assignmentId,
				assignment.IsActive);
		}
		catch (BusinessException ex) when (ex.Code == HRErrorCodes.HrPolicyAssignmentOverlap)
		{
			var conflict = ReadAssignmentConflict(ex);
			var isConfirmableEmployeeOverrideRepair = targetType == HrPolicyAssignmentTargetType.Employee &&
				assignmentId.HasValue &&
				string.Equals(action, EmployeeOverrideUpsertAction, StringComparison.OrdinalIgnoreCase);
			preview.Warnings.Add(new HrPolicyImpactWarningDto
			{
				Severity = isConfirmableEmployeeOverrideRepair ? "warning" : "blocking",
				Code = ex.Code,
				Conflict = conflict,
				Message = isConfirmableEmployeeOverrideRepair
					? BuildOverlapMessage(conflict, "Confirming this change will deactivate the competing override.")
					: BuildOverlapMessage(conflict, "Adjust the dates, deactivate the conflicting assignment, or edit it instead.")
			});
		}
	}

	private static HrPolicyAssignmentConflictDto? ReadAssignmentConflict(BusinessException exception)
	{
		var rawConflict = exception.Data["conflict"]?.ToString();
		if (string.IsNullOrWhiteSpace(rawConflict))
		{
			return null;
		}

		try
		{
			return JsonSerializer.Deserialize<HrPolicyAssignmentConflictDto>(rawConflict);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static string BuildOverlapMessage(HrPolicyAssignmentConflictDto? conflict, string resolution)
	{
		if (conflict == null)
		{
			return $"This assignment overlaps an existing active assignment for the same target and date range. {resolution}";
		}

		var target = conflict.TargetDisplayName ?? conflict.TargetKey;
		var start = conflict.EffectiveFrom.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
		var end = conflict.EffectiveTo?.ToString("dd MMM yyyy", CultureInfo.InvariantCulture) ?? "No end date";
		var leave = conflict.LeavePolicyName ?? "No leave policy";
		return $"Conflicts with an existing active assignment for {target} " +
			$"({start} - {end}). Payroll: {conflict.PayrollPolicyName}; " +
			$"attendance: {conflict.AttendancePolicyName}; leave: {leave}. {resolution}";
	}
}
