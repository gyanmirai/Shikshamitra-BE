using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.WorkShifts;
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
	HrPolicyAffectedEmployeeResolver scopedEmployees,
	HrPolicyEffectiveAssignmentConflictBuilder effectiveConflictBuilder,
	HrPolicyAssignmentReferenceWarningService referenceWarningService,
	HrPolicyPayrollRiskReader payrollRiskReader,
	HrPolicyAssignmentOverlapChecker overlapChecker,
	HrPolicyEmployeeOverrideReader overrides,
	IRepository<HrPolicyAssignment, Guid> assignmentRepository,
	ICurrentTenant currentTenant,
	ICurrentUser currentUser,
	IAsyncQueryableExecuter asyncExecuter,
	EmployeeShiftResolver shiftResolver)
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
		var affectedEmployees = await ResolveAffectedEmployeesAsync(targetType, targetKey, isDelete,
			assignment.AcademicYearId, assignment.EffectiveFrom, assignment.EffectiveTo);
		preview.AffectedEmployeeCount = affectedEmployees.ActiveIds.Count;
		var (visible, sample) = await scopedEmployees.ReadVisibleAsync(affectedEmployees.ActiveIds, assignment.AcademicYearId);
		preview.AssessmentFingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
			System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
			{
				Active = affectedEmployees.ActiveIds.Order(),
				Payroll = affectedEmployees.PayrollIds.Order()
			})));
		var currentShifts = await shiftResolver.ForDateAsync(sample.Select(x => x.Id), await shiftResolver.TodayAsync());
		preview.AffectedEmployees = sample
			.Select(employee => HrPolicyAssignmentProjection.MapAffectedEmployee(employee, currentShifts.GetValueOrDefault(employee.Id)?.Id))
			.ToList();
		var otherOverrides = await FindOtherOverridesAsync(action, assignment, targetType, targetKey, existing);
		if (otherOverrides.Count > 0 || AssignmentChangeCanAffectPayroll(
				action,
				existing,
				targetType,
				targetKey,
				assignment,
				isDelete))
		{
			await AddAssignmentPayrollRiskAsync(preview, affectedEmployees, assignment, existing, targetType, targetKey, otherOverrides);
		}
		HrPolicyImpactWarningBuilder.AddLockedPayrollWarning(preview);
		if (!isDelete && referencesAreUsable && visible != null)
		{
			preview.EffectiveAssignmentConflicts = await effectiveConflictBuilder.BuildAsync(
				targetType,
				targetKey,
				assignment,
				visible,
				assignmentId);
		}

		preview.AffectedAssignmentCount = otherOverrides.Count + (isEmployeeOverrideDisable ? 0 : 1);

		if (!isDelete)
		{
			await AddOverlapWarningAsync(preview, action, targetType, targetKey, assignment, assignmentId);
		}

		HrPolicyImpactWarningBuilder.AddAffectedEmployeeNotice(preview, warnWhenEmpty: true);

		var proposal = HrPolicyImpactFingerprintBuilder.BuildAssignment(
			currentTenant.Id, currentUser.Id, action, targetType, targetKey, assignment, existing, otherOverrides);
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
		bool allowMissingTarget, Guid year, DateTime from, DateTime? to)
	{
		try
		{
			return await employeePreviewResolver.ResolveAsync(targetType, targetKey, year, from, to);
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
