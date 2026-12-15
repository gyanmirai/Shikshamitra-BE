using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms.Services;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment.Dtos;
using Volo.Abp;

namespace ShikshaMitra.Finance.Fees.StudentFeeAssignment;

public partial class StudentFeeStructureAppService
{
	internal async Task<AdmissionFeeAssignmentEditorDto> GetAdmissionAssignmentEditorAsync(
		AdmissionFinanceContext source, bool canCollect, StudentFeeAssignmentPreviewDto? saved = null)
	{
		if (saved != null)
		{
			return new() { IsPrepared = true, Structure = new()
			{
				Id = saved.StructureId, Name = saved.StructureName, RevisionNumber = saved.RevisionNumber,
				AcademicYearId = saved.AcademicYearId, StandardId = source.StandardId,
				Heads = saved.Heads, Policies = saved.Policies.Where(p => p.Family is "refund" or "collection").ToList()
			} };
		}

		var structure = await feeStructureRepository.GetAsync(source.StructureId!.Value);
		var year = await academicYearRepository.GetAsync(source.AcademicYearId);
		var board = await LoadAssignmentBoardAsync(source.BoardId);
		var hasBoardDates = board != null && HasAssignmentBoardDates(board, year);
		var details = await LoadAssignmentDetailsAsync(structure.Id);
		var names = await LoadAssignmentHeadsAsync(details.Select(d => d.FeeHeadId).Distinct().ToList());
		var terms = await LoadAssignmentTermsAsync(details.Where(d => d.IsVariable && !d.IsOneTime));
		var scheduleResolver = LazyServiceProvider.LazyGetRequiredService<PaymentTermScheduleResolver>();
		var defaultIds = StructurePolicyVersions(structure).Values.OfType<Guid>();
		var defaults = await ReadPolicyVersionsAsync(defaultIds);
		var canOverridePolicies = canCollect && await AuthorizationService.IsGrantedAsync(PolicyPermission);
		return new()
		{
			CanOverrideDates = canCollect && await AuthorizationService.IsGrantedAsync(
				ShikshaMitraSubmodulePermissions.Finance.Policies_ProrationPolicy.OverrideChargePeriod),
			CanOverridePolicies = canOverridePolicies,
			PolicyOptions = canOverridePolicies ? (await ReadCurrentPolicyOptionsAsync(source.AcademicYearId))
				.Where(p => (p.PolicyType is "refund" or "collection") && IsEffectiveVersion(p))
				.OrderBy(p => p.PolicyName).Select(ToAssignmentPolicy).ToList() : [],
			Structure = new()
			{
				Id = structure.Id, Name = structure.Name, RevisionNumber = structure.RevisionNumber,
				AcademicYearId = source.AcademicYearId, StandardId = source.StandardId,
				BoardStartDate = hasBoardDates ? DateTime.SpecifyKind(board!.StartDate.Date, DateTimeKind.Utc) : null,
				BoardEndDate = hasBoardDates ? DateTime.SpecifyKind(board!.EndDate.Date, DateTimeKind.Utc) : null,
				Total = details.Sum(detail => detail.Amount ?? 0m),
				Policies = defaults.Values.OfType<ShikshaMitra.Domain.Finance.Policies.FinancePolicyVersion>()
					.Where(p => p.PolicyType is "refund" or "collection").Select(ToAssignmentPolicy).ToList(),
				Heads = details.Select(detail => new AssignmentHeadDto
				{
					FeeHeadId = detail.FeeHeadId, FeeHeadName = names[detail.FeeHeadId].Name,
					IsVariable = detail.IsVariable, IsOptional = detail.IsOptional, IsOneTime = detail.IsOneTime,
					Included = !detail.IsOptional || source.OptionalHeadIds.Contains(detail.FeeHeadId),
					ConfiguredAmount = detail.MonthlyRate ?? detail.Amount,
					PaymentTermId = detail.PaymentTermId, PaymentTermVersionId = detail.PaymentTermVersionId,
					AmountBasis = detail.MonthlyRate.HasValue ? "MonthlyRate" : detail.IsVariable ? "CoverageTotal" : detail.IsOneTime ? "OneTime" : "AnnualTotal",
					SupportsMonthlyRate = detail.IsVariable && SupportsMonthlyRate(detail)
				}).ToList()
			}
		};

		bool SupportsMonthlyRate(FeeStructureDetail detail)
		{
			if (detail.IsOneTime || !detail.PaymentTermVersionId.HasValue) return false;
			try
			{
				return MonthlyFeePricing.SupportsMonthlyPricing(scheduleResolver.ResolveFromTerms(detail, terms).Installments);
			}
			catch (BusinessException)
			{
				// The assignment preview reports the unavailable payment term.
				return false;
			}
		}
	}

	internal async Task ValidateAdmissionAssignmentInputAsync(AdmissionFinanceContext source, AdmissionFeeAssignmentInput input)
	{
		if (input.ExpectedStructureId.HasValue && input.ExpectedStructureId != source.StructureId)
			throw new BusinessException(AssignmentErrorCodes.StructureMismatch);
		if (input.ExpectedOptionalHeadIds is { } expected &&
			(expected.Count > 200 || !expected.Order().SequenceEqual(source.OptionalHeadIds.Order())))
			throw new BusinessException(AssignmentErrorCodes.StructureMismatch);
		if (input.ServicePeriods == null || input.ServicePeriods.Count > 200 ||
			input.ServicePeriods.Any(p => p == null || p.Source != "ManualOverride" || p.FeeHeadId == Guid.Empty) ||
			input.ServicePeriods.Select(p => p.FeeHeadId).Distinct().Count() != input.ServicePeriods.Count)
			throw new BusinessException(AssignmentErrorCodes.InvalidInput);
		ValidatePolicies(input.Policies);
		if (input.Policies.Any(p => p.Family is not ("refund" or "collection") || !p.VersionId.HasValue) ||
			input.Policies.Count > 0 && (string.IsNullOrWhiteSpace(input.AssignmentPolicyOverrideReason) || input.AssignmentPolicyOverrideReason.Trim().Length > 500))
			throw new BusinessException(AssignmentErrorCodes.InvalidInput);
		if (input.ServicePeriods.Count > 0 || input.Policies.Count > 0)
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.Add);
		if (input.ServicePeriods.Count > 0)
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Policies_ProrationPolicy.OverrideChargePeriod);
		if (input.Policies.Count > 0)
			await AuthorizationService.CheckAsync(PolicyPermission);
	}

	// This internal calculation entry point cannot assign or change a Student's enrollment.
	[RemoteService(false)]
	public async Task<AdmissionAssignmentPreparation> PrepareAdmissionAsync(
		AdmissionFinanceContext source, Guid accountId, IReadOnlyList<VariableFeeHeadAmountDto> variableHeads,
		Guid? prorationPolicyVersionId = null, string? policyOverrideReason = null, bool requireOverrideReason = true,
		AdmissionFeeAssignmentInput? configuration = null, bool allowIncompletePreview = false)
	{
		if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.View) &&
			!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_FeeCollections.Add))
			throw new Volo.Abp.Authorization.AbpAuthorizationException();
		if (!source.StructureId.HasValue || !source.StructureRevision.HasValue || accountId == Guid.Empty)
			throw new BusinessException(AssignmentErrorCodes.StructureMismatch);
		var input = new AssignStudentFeeStructureDto
		{
			AcademicYearId = source.AcademicYearId, StandardFeeStructureId = source.StructureId.Value,
			SelectedOptionalFeeHeadIds = source.OptionalHeadIds.ToList(), VariableFeeHeads = variableHeads.ToList(),
			ServicePeriods = configuration?.ServicePeriods ?? [], Policies = configuration?.Policies ?? []
		};
		var resolver = LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.Policies.AdmissionProrationPolicyResolver>();
		var year = await academicYearRepository.GetAsync(source.AcademicYearId);
		var prorationEligible = source.JoiningDate.HasValue && UsesAdmissionProration(source.JoiningDate, year.StartDate);
		if (!prorationEligible && prorationPolicyVersionId.HasValue)
			throw new BusinessException(AssignmentErrorCodes.InvalidInput)
				.WithData("Reason", "A proration policy can only be selected for a joining date after the academic-year start date.");
		// An unknown date must still be validated against the default policy's
		// applicable recurring fees. A known date on or before the start bypasses proration.
		var defaultProration = UsesAdmissionProration(source.JoiningDate, year.StartDate)
			? await resolver.ResolveAsync(source.AcademicYearId, source.StructureId)
			: null;
		var proration = prorationPolicyVersionId.HasValue && prorationPolicyVersionId != defaultProration?.Id
			? await resolver.ResolveActiveVersionAsync(source.AcademicYearId, prorationPolicyVersionId.Value)
			: defaultProration;
		var isOverride = proration?.Id != defaultProration?.Id;
		if (isOverride)
		{
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.OverridePolicies);
			if (requireOverrideReason && (string.IsNullOrWhiteSpace(policyOverrideReason) || policyOverrideReason.Trim().Length > 500))
				throw new BusinessException(AssignmentErrorCodes.InvalidInput);
		}
		var prorationOverrideReason = isOverride
			? string.IsNullOrWhiteSpace(policyOverrideReason)
				? "Selected by authorized staff during Admission fee preparation."
				: policyOverrideReason.Trim()
			: null;
		input.PolicyOverrideReason = input.Policies.Count > 0
			? configuration?.AssignmentPolicyOverrideReason?.Trim() : prorationOverrideReason;
		var prepared = await PrepareForContextAsync(input, new(accountId, source.StudentId, source.StandardId, source.BoardId,
			source.MediumId, source.StructureRevision.Value, source.SourceRevision, source.JoiningDate, proration, source.ApplicationId,
			IsProrationOverride: isOverride), allowIncompletePreview: allowIncompletePreview);
		for (var i = 0; i < prepared.Dues.Count; i++) prepared.Preview.Lines[i].DueFeeId = prepared.Dues[i].Id;
		if (input.Policies.Count > 0) prepared.Preview.AdmissionProrationOverrideReason = prorationOverrideReason;
		prepared.Preview.HasAdmissionAssignmentOverrides = input.Policies.Count > 0 || input.ServicePeriods.Count > 0;
		var fingerprint = Hash(new { source.StructureId, source.StructureRevision,
			Heads = source.OptionalHeadIds.Order().ToArray(), Variables = variableHeads.OrderBy(h => h.FeeHeadId).ToArray(), source.JoiningDate,
			ProrationVersion = proration?.Id, PolicyOverrideReason = input.PolicyOverrideReason });
		if (prepared.Preview.HasAdmissionAssignmentOverrides)
			fingerprint = Hash(new { Legacy = fingerprint, ServicePeriods = input.ServicePeriods.OrderBy(p => p.FeeHeadId),
				Policies = input.Policies.OrderBy(p => p.Family), ProrationOverrideReason = prorationOverrideReason });
		return new(prepared.Structure, prepared.Preview, prepared.Dues, fingerprint);
	}

	// An unknown date still needs the default policy to check whether a joining date is required.
	internal static bool UsesAdmissionProration(DateTime? joiningDate, DateTime yearStart) =>
		!joiningDate.HasValue || joiningDate.Value.Date > yearStart.Date;

	private sealed record AdmissionAssignmentContext(Guid? AccountId, Guid? StudentId, Guid StandardId,
		Guid BoardId, Guid MediumId, int? StructureRevision, string SourceRevision, DateTime? JoiningDate,
		ShikshaMitra.Domain.Finance.Policies.FinancePolicyVersion? Proration, Guid ApplicationId,
		bool IsFinanceAssignment = false, bool IsProrationOverride = false);
}

public sealed record AdmissionAssignmentPreparation(FeeStructure Structure, StudentFeeAssignmentPreviewDto Preview,
	List<DueFee> Dues, string Fingerprint);
