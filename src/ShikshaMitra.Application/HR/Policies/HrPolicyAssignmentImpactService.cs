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
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAssignmentImpactService(
	HrPolicyImpactConfirmationService confirmationService,
	HrPolicyAssignmentTargetValidator targetValidator,
	HrPolicyAssignmentEmployeePreviewResolver employeePreviewResolver,
	HrPolicyEffectiveAssignmentConflictBuilder effectiveConflictBuilder,
	HrPolicyAssignmentReferenceWarningService referenceWarningService,
	HrPolicyPayrollRiskReader payrollRiskReader,
	HrPolicyAssignmentOverlapChecker overlapChecker,
	HrPolicyEmployeeOverrideImpactCounter employeeOverrideImpactCounter,
	IRepository<HrPolicyAssignment, Guid> assignmentRepository,
	ICurrentTenant currentTenant,
	ICurrentUser currentUser,
	IAsyncQueryableExecuter asyncExecuter, EmployeeShiftResolver shiftResolver)
	: ITransientDependency
{
	public const string EmployeeOverrideUpsertAction = "employee-override-upsert";
	public const string EmployeeOverrideDisableAction = "employee-override-disable";

	public async Task<HrPolicyImpactPreviewDto> PreviewImpactAsync(HrPolicyAssignmentImpactPreviewRequestDto input)
	{
		var (preview, proposal) = await AssessAsync(input);
		await confirmationService.AttachTokenAsync(preview, proposal);
		HrPolicyImpactWarningBuilder.FinalizeSummary(preview);
		return preview;
	}

	private async Task<(HrPolicyImpactPreviewDto Preview, string Proposal)> AssessAsync(
		HrPolicyAssignmentImpactPreviewRequestDto input)
	{
		var assignment = input.Assignment;
		var targetType = HrPolicyMapping.ParseAssignmentTargetType(assignment.TargetType);
		var targetKey = HrPolicyAssignment.NormalizeTargetKey(targetType, assignment.TargetKey);
		var action = NormalizeAction(input.Action);
		var assignmentId = await ResolvePreviewAssignmentIdAsync(input.AssignmentId, action, targetType, targetKey, assignment);
		var existing = assignmentId.HasValue ? await assignmentRepository.FindAsync(assignmentId.Value) : null;
		var isEmployeeOverrideDisable = string.Equals(action, EmployeeOverrideDisableAction, StringComparison.OrdinalIgnoreCase);
		var isDelete = string.Equals(action, "delete", StringComparison.OrdinalIgnoreCase) || isEmployeeOverrideDisable;
		if (!isDelete)
		{
			await targetValidator.ValidateTargetAsync(targetType, targetKey, assignment.AcademicYearId);
		}

		var preview = new HrPolicyImpactPreviewDto
		{
			PolicyType = "assignment",
			PolicyId = assignmentId,
			AcademicYearId = assignment.AcademicYearId,
			Action = action,
			ProposedVersion = assignmentId.HasValue ? 2 : 1
		};

		var referencesAreUsable = isDelete ||
			await referenceWarningService.AddReferenceWarningsAsync(preview, assignment);
		var affectedEmployees = await ResolveAffectedEmployeesAsync(targetType, targetKey, isDelete);
		preview.AffectedEmployeeCount = affectedEmployees.Count;
		var currentShifts = await shiftResolver.ForDateAsync(affectedEmployees.Sample.Select(x => x.Id), await shiftResolver.TodayAsync());
		preview.AffectedEmployees = affectedEmployees.Sample
			.Select(employee => HrPolicyAssignmentProjection.MapAffectedEmployee(employee, currentShifts.GetValueOrDefault(employee.Id)?.Id))
			.ToList();
		if (AssignmentChangeCanAffectPayroll(
				action,
				existing,
				targetType,
				targetKey,
				assignment,
				isDelete))
		{
			await AddAssignmentPayrollRiskAsync(preview, affectedEmployees, assignment);
		}
		HrPolicyImpactWarningBuilder.AddLockedPayrollWarning(preview);
		if (!isDelete && referencesAreUsable)
		{
			preview.EffectiveAssignmentConflicts = await effectiveConflictBuilder.BuildAsync(
				targetType,
				targetKey,
				assignment,
				preview.AffectedEmployees,
				assignmentId);
		}

		preview.AffectedAssignmentCount = isEmployeeOverrideDisable
			? await employeeOverrideImpactCounter.CountActiveAsync(assignment, targetType, targetKey)
			: 1;

		if (!isDelete)
		{
			await AddOverlapWarningAsync(preview, action, targetType, targetKey, assignment, assignmentId);
		}

		if (preview.AffectedEmployeeCount == 0)
		{
			preview.Warnings.Add(new HrPolicyImpactWarningDto
			{
				Severity = "warning",
				Code = HRErrorCodes.HrPolicyNoAffectedEmployees,
				Message = "No active staff currently match this assignment target."
			});
		}
		else
		{
			preview.Warnings.Add(new HrPolicyImpactWarningDto
			{
				Severity = "info",
				Code = HRErrorCodes.AffectedEmployees,
				Message = $"{preview.AffectedEmployeeCount} staff may be affected."
			});
		}

		var proposal = HrPolicyImpactFingerprintBuilder.BuildAssignment(
			currentTenant.Id, currentUser.Id, action, targetType, targetKey, assignment, existing);
		return (preview, proposal);
	}

	public async Task EnsureAssignmentImpactConfirmedAsync(
		string action,
		Guid? assignmentId,
		CreateUpdateHrPolicyAssignmentDto input)
	{
		var (preview, proposal) = await AssessAsync(new HrPolicyAssignmentImpactPreviewRequestDto
		{
			Action = action,
			AssignmentId = assignmentId,
			Assignment = input
		});
		await confirmationService.EnsureConfirmedAsync(preview, input.ConfirmationToken, proposal);
	}

	public Task ValidateReferencesAsync(CreateUpdateHrPolicyAssignmentDto input) =>
		targetValidator.ValidateReferencesAsync(input);

	public Task ValidateTargetAsync(HrPolicyAssignmentTargetType targetType, string targetKey, Guid academicYearId) =>
		targetValidator.ValidateTargetAsync(targetType, targetKey, academicYearId);

	private static string NormalizeAction(string? action) =>
		string.IsNullOrWhiteSpace(action) ? "update" : action.Trim().ToLowerInvariant();

	private async Task<Guid?> ResolvePreviewAssignmentIdAsync(
		Guid? assignmentId,
		string action,
		HrPolicyAssignmentTargetType targetType,
		string targetKey,
		CreateUpdateHrPolicyAssignmentDto assignment)
	{
		if (assignmentId.HasValue ||
			targetType != HrPolicyAssignmentTargetType.Employee ||
			(!string.Equals(action, EmployeeOverrideUpsertAction, StringComparison.OrdinalIgnoreCase) &&
			 !string.Equals(action, EmployeeOverrideDisableAction, StringComparison.OrdinalIgnoreCase)))
		{
			return assignmentId;
		}

		var effectiveEnd = assignment.EffectiveTo?.Date ?? DateTime.MaxValue.Date;
		var start = assignment.EffectiveFrom.Date;
		var query = await assignmentRepository.GetQueryableAsync();
		var existing = await asyncExecuter.FirstOrDefaultAsync(query
			.Where(x =>
				x.AcademicYearId == assignment.AcademicYearId &&
				x.TargetType == targetType &&
				x.TargetKey == targetKey &&
				x.IsActive &&
				x.EffectiveFrom <= effectiveEnd &&
				(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= start))
			.OrderByDescending(x => x.Priority)
			.ThenByDescending(x => x.EffectiveFrom)
			.ThenBy(x => x.Id));

		return existing?.Id;
	}

	private async Task<AffectedEmployeePreview> ResolveAffectedEmployeesAsync(
		HrPolicyAssignmentTargetType targetType,
		string targetKey,
		bool allowMissingTarget)
	{
		try
		{
			return await employeePreviewResolver.ResolveAsync(targetType, targetKey);
		}
		catch (EntityNotFoundException) when (allowMissingTarget)
		{
			return AffectedEmployeePreview.Empty;
		}
	}

	private static bool IsExistingAssignmentUpdate(string action) =>
		string.Equals(action, "update", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(action, EmployeeOverrideUpsertAction, StringComparison.OrdinalIgnoreCase);
}
