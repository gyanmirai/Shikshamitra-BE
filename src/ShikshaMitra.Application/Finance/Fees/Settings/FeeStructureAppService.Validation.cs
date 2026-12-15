using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms.Dtos;
using Volo.Abp;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class FeeStructureAppService
{
	private static readonly JsonSerializerOptions SnapshotOptions = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };
	private const int MaxNewStructureNameLength = 60;

	private static List<string> GetCandidateShapeErrors(StandardFeeStructureRequest candidate, FeeStructure? current)
	{
		var errors = new StandardFeeStructureRequestValidator().Validate(candidate).Errors
			.Select(error => error.ErrorMessage).ToList();
		var name = candidate.Name?.Trim();
		// Existing longer names remain valid when the name itself has not changed.
		if (name is { Length: > MaxNewStructureNameLength } &&
			!string.Equals(name, current?.Name, StringComparison.Ordinal))
			errors.Add($"Use at most {MaxNewStructureNameLength} characters for the fee structure name.");
		return errors;
	}

	private async Task<FeeStructurePreviewDto> ValidateCandidateAsync(Guid metadataId, Guid standardId,
		StandardFeeStructureRequest candidate, FeeStructure? current, bool publishing)
	{
		var scope = await EnsureStandardScopeAsync(standardId);
		var metadata = await GetMetadataReferenceAsync(metadataId);
		if (scope.AcademicYearId != metadata.AcademicYearId || scope.EducationBoardId != metadata.AcademicBoardId || scope.EducationMediumId != metadata.AcademicMediumId)
			throw new BusinessException(FeeStructureErrorCodes.ScopeMismatch);
		candidate.ReceiptBookId = null; // Retired input; historical aggregate storage is left intact.
		var result = new FeeStructurePreviewDto { Candidate = candidate };
		result.Errors.AddRange(GetCandidateShapeErrors(candidate, current));
		if (result.Errors.Count > 0) return result;
		if (publishing && candidate.FeeHeads.Count == 0) result.Errors.Add("Add at least one Fee Head before publishing.");
		if (candidate.FeeHeads.Select(x => x.FeeHeadId).Distinct().Count() != candidate.FeeHeads.Count)
			result.Errors.Add("A Fee Head can appear only once in a structure.");
		var ids = candidate.FeeHeads.Select(x => x.FeeHeadId).Distinct().ToList();
		var heads = await feeHeadRepository.GetListAsync(x => ids.Contains(x.Id));
		var previousLines = current?.FeeStructureDetails.ToDictionary(x => x.Id);
		var headsById = heads.ToDictionary(x => x.Id);
		if (heads.Count != ids.Count || heads.Any(x => x.AcademicYearId != metadata.AcademicYearId || !x.IsActive) ||
			candidate.FeeHeads.Any(line => headsById.GetValueOrDefault(line.FeeHeadId)?.FeeCategory is { IsActive: false } &&
				(!line.Id.HasValue || previousLines?.GetValueOrDefault(line.Id.Value)?.FeeHeadId != line.FeeHeadId)))
			result.Errors.Add("Select active Fee Heads from this academic year.");
		foreach (var line in candidate.FeeHeads.Where(x => x.Id.HasValue))
			if (previousLines?.GetValueOrDefault(line.Id!.Value)?.FeeHeadId != line.FeeHeadId)
				result.Errors.Add("A Fee Head line no longer belongs to this draft. Refresh the structure.");
		var board = await GetBoardCalendarAsync(metadata.AcademicBoardId!.Value);
		var year = await academicYearRepository.GetAsync(metadata.AcademicYearId!.Value);
		var termIds = candidate.FeeHeads.Where(x => x.PaymentTermId.HasValue).Select(x => x.PaymentTermId!.Value).Distinct().ToArray();
		var terms = termIds.Length == 0 ? new Dictionary<Guid, PaymentTerm>() :
			(await paymentTermRepository.GetListAsync(x => Enumerable.Contains(termIds, x.Id))).ToDictionary(x => x.Id);
		var accountingValidity = new Dictionary<Guid, bool>();
		foreach (var line in candidate.FeeHeads)
		{
			var head = headsById.GetValueOrDefault(line.FeeHeadId);
			if (head == null) continue;
			var coverage = new FeeStructureCoverageDto { FeeHeadId = head.Id, Name = head.Name };
			result.Coverage.Add(coverage);
			if (!accountingValidity.TryGetValue(head.IncomeCategoryId, out var accountingReady))
			{
				try { await accountingManager.GetValidMappingAsync(year.Id, head.IncomeCategoryId); accountingReady = true; }
				catch (BusinessException) { accountingReady = false; }
				accountingValidity[head.IncomeCategoryId] = accountingReady;
			}
			coverage.Accounting = accountingReady ? "Ready" : "Mapping needs attention";
			if (!accountingReady && publishing) result.Errors.Add($"{head.Name}: configure an active Income Category.");
			if (!line.PaymentTermId.HasValue)
			{
				if (line.PaymentTermVersionId.HasValue || line.InstallmentOverrides.Count > 0 || line.ScheduleMode != ScheduleMode.Inherited)
					result.Errors.Add($"{head.Name}: select a complete Payment Term/version before adding overrides.");
				if (publishing) result.Errors.Add($"{head.Name}: select a published Payment Term. The amount is the total for its service coverage.");
				continue;
			}
			try
			{
				var term = terms.GetValueOrDefault(line.PaymentTermId.Value);
				var version = term?.Versions.SingleOrDefault(x => x.Id == line.PaymentTermVersionId);
				var previousLine = line.Id.HasValue ? previousLines?.GetValueOrDefault(line.Id.Value) : null;
				var retainedSchedule = previousLine != null && previousLine.FeeHeadId == line.FeeHeadId &&
					previousLine.PaymentTermId == line.PaymentTermId &&
					previousLine.PaymentTermVersionId == line.PaymentTermVersionId;
				if (term == null || term.AcademicYearId != year.Id || term.BoardId != board.Id ||
					version == null || version.Status is not (PaymentTermVersionStatus.Published or PaymentTermVersionStatus.Superseded) ||
					(!retainedSchedule && (term.Status != PaymentTermStatus.Active || version.Status != PaymentTermVersionStatus.Published)))
					throw new BusinessException(FeeStructureErrorCodes.VersionMismatch);
				if (line.ScheduleMode == ScheduleMode.Inherited && line.InstallmentOverrides.Count > 0 ||
					line.ScheduleMode == ScheduleMode.Customized && line.InstallmentOverrides.Count == 0 ||
					line.InstallmentOverrides.Select(x => x.SourcePaymentTermInstallmentId).Distinct().Count() != line.InstallmentOverrides.Count)
					throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration);
				foreach (var change in line.InstallmentOverrides)
				{
					var source = version.Installments.SingleOrDefault(x => x.Id == change.SourcePaymentTermInstallmentId);
					if (source == null || source.Sequence != change.Sequence || source.Name != change.Name)
						throw new BusinessException(FeeStructureErrorCodes.VersionMismatch);
				}
				var detail = new FeeStructureDetail(GuidGenerator.Create(), CurrentTenant.Id, current?.Id ?? Guid.NewGuid(), line.FeeHeadId,
					line.MonthlyRate.HasValue ? 0m : line.Amount, line.IsOneTime, line.IsOptional, line.PayableMonth, line.PayableYear, line.IsVariable);
				AttachSchedule(detail, line);
				var resolved = scheduleResolver.Resolve(detail, term);
				var installments = resolved.Installments.Select(x => new CreatePaymentTermInstallmentDto
				{
					Sequence = x.Sequence, Name = x.Name, CoverageStartDate = x.CoverageStartDate, CoverageEndDate = x.CoverageEndDate,
					DemandDate = x.DemandDate, DueDate = x.DueDate, AllocationPercentage = x.AllocationPercentage
				}).ToList();
				PaymentTermInstallmentValidator.PrepareAndValidate(version.DemandGenerationRule, version.DemandOffsetDays, installments, board.StartDate, board.EndDate);
				if (installments.Sum(x => x.AllocationPercentage) != 100m || resolved.Installments.Any(x => x.CalculatedAmount < 0))
					throw new BusinessException(PaymentTermErrorCodes.PercentageTotalNot100);
				if (line.MonthlyRate.HasValue)
				{
					detail.UpdateConfiguration(0m, line.IsOneTime, line.IsOptional, line.PayableMonth, line.PayableYear, line.IsVariable, line.MonthlyRate);
					resolved = scheduleResolver.Resolve(detail, term);
					line.Amount = resolved.AnnualAmount;
					if (line.Amount > 9999999999.99m)
					{
						result.Errors.Add($"{head.Name}: the monthly amount produces a term total above the allowed limit.");
						continue;
					}
				}
				result.Schedules.Add(new ResolvedFeeHeadScheduleDto
				{
					FeeHeadId = head.Id, FeeHeadName = head.Name, AnnualAmount = line.Amount, PaymentTermId = term.Id, PaymentTermName = term.Name,
					PaymentTermVersionId = version.Id, VersionNumber = version.VersionNumber, ScheduleMode = line.ScheduleMode, IsValid = true,
					Installments = resolved.Installments.Select(x => new ResolvedInstallmentDto
					{
						PaymentTermInstallmentId = x.PaymentTermInstallmentId,
						Sequence = x.Sequence, Name = x.Name, CoverageStartDate = x.CoverageStartDate, CoverageEndDate = x.CoverageEndDate,
						DemandDate = x.DemandDate, DueDate = x.DueDate, AllocationPercentage = x.AllocationPercentage, CalculatedAmount = x.CalculatedAmount
					}).ToList()
				});
			}
			catch (BusinessException error)
			{
				var reason = error.Data["Reason"] as string;
				result.Errors.Add($"{head.Name}: {reason ?? $"the Payment Term or customized schedule is invalid ({error.Code})."}");
			}
		}

		var availableVersions = await ActivePolicyVersionsAsync(year.Id,
			new[] { candidate.CollectionPolicyId, candidate.ConcessionPolicyId, candidate.RefundPolicyId, candidate.ProrationPolicyId }
				.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray());
		async Task<FinancePolicyVersion?> Resolve(string family, Guid? id, Guid? selected, Guid? previousId, Guid? previousVersion, bool required)
		{
			if (!id.HasValue)
			{
				if (selected.HasValue) result.Errors.Add($"{family}: a version requires its policy.");
				if (required && publishing) result.Errors.Add($"Select an active {family} policy.");
				return null;
			}
			// Old callers may omit the assertion; an existing attachment must retain its exact version.
			var effective = selected ?? (id == previousId ? previousVersion : null);
			var versions = availableVersions.Where(x => x.PolicyType == family && x.PolicyId == id).OrderByDescending(x => x.VersionNumber).ToList();
			var version = effective.HasValue ? versions.SingleOrDefault(x => x.Id == effective) : versions.FirstOrDefault();
			var familyLabel = $"{char.ToUpperInvariant(family[0])}{family[1..]} Policy";
			if (version != null && (id != previousId || version.Id != previousVersion))
			{
				var currentNumber = family switch
				{
					"collection" => (await collectionPolicyRepository.GetAsync(id.Value)).Version,
					"concession" => (await concessionPolicyRepository.GetAsync(id.Value)).Version,
					"refund" => (await refundPolicyRepository.GetAsync(id.Value)).Version,
					"proration" => (await prorationPolicyRepository.GetAsync(id.Value)).Version,
					_ => 0
				};
				if (version.VersionNumber != currentNumber)
					result.Errors.Add($"{familyLabel} \"{version.PolicyName}\": selected snapshot v{version.VersionNumber}; current active version v{currentNumber}. Refresh and select the current policy version before copying or attaching it.");
			}
			if (version == null)
			{
				var historical = (await financePolicyVersionRepository.GetListAsync(x => x.PolicyType == family && x.PolicyId == id && x.AcademicYearId == year.Id))
					.SingleOrDefault(x => x.Id == effective);
				if (id == previousId && effective == previousVersion && historical is { Status: "Active" })
					return historical;
				var label = historical == null ? familyLabel : $"{familyLabel} \"{historical.PolicyName}\" (selected snapshot v{historical.VersionNumber})";
				result.Errors.Add($"{label}: selected policy/version is unavailable, inactive or belongs to another academic year. Refresh and select an active current version.");
			}
			return version;
		}
		var collection = await Resolve("collection", candidate.CollectionPolicyId, candidate.CollectionPolicyVersionId, current?.CollectionPolicyId, current?.CollectionPolicyVersionId, true);
		// Legacy attachments remain validated; concession setup is no longer required for publication.
		var concession = await Resolve("concession", candidate.ConcessionPolicyId, candidate.ConcessionPolicyVersionId, current?.ConcessionPolicyId, current?.ConcessionPolicyVersionId, false);
		var refund = await Resolve("refund", candidate.RefundPolicyId, candidate.RefundPolicyVersionId, current?.RefundPolicyId, current?.RefundPolicyVersionId, false);
		candidate.CollectionPolicyVersionId = collection?.Id;
		candidate.ConcessionPolicyVersionId = concession?.Id;
		candidate.RefundPolicyVersionId = refund?.Id;
		var previousProration = current?.GetExplicitProrationPolicyVersionId();
		var proration = await Resolve("proration", candidate.ProrationPolicyId, candidate.ProrationPolicyVersionId,
			previousProration.HasValue ? current!.ProrationPolicyId : null, previousProration, true);
		candidate.ProrationPolicyVersionId = proration?.Id;
		foreach (var version in new[] { collection, concession, refund, proration }.Where(x => x != null))
			result.PolicyLabels[version!.PolicyType] = $"{version.PolicyName} · v{version.VersionNumber}";
		try
		{
			var cp = collection == null ? null : CollectionPolicySnapshot.Deserialize(collection.SnapshotJson);
			var cn = concession == null ? null : JsonSerializer.Deserialize<ConcessionPolicySnapshot>(concession.SnapshotJson, SnapshotOptions);
			var rp = refund == null ? null : JsonSerializer.Deserialize<RefundPolicySnapshot>(refund.SnapshotJson, SnapshotOptions);
			var pp = proration == null ? null : JsonSerializer.Deserialize<ProrationPolicySnapshot>(proration.SnapshotJson, SnapshotOptions);
			if (proration != null && (pp?.Rules == null || pp.PolicyId != proration.PolicyId || pp.AcademicYearId != year.Id))
				throw new JsonException("Invalid proration policy snapshot.");
			if (collection != null && (cp == null || string.IsNullOrWhiteSpace(cp.PolicyCode) || cp.LateFeeApplyOnFeeHeads == null) ||
				concession != null && (cn == null || cn.PolicyId != concession.PolicyId || cn.AcademicYearId != year.Id) ||
				refund != null && (rp == null || rp.PolicyId != refund.PolicyId || rp.AcademicYearId != year.Id || rp.ApplicableFeeHeadIds == null))
				throw new JsonException("Invalid policy snapshot identity or rules.");
			var eligible = heads.Where(x => x.IsConcessionApplied).Select(x => x.Id).ToHashSet();
			if (cn != null && candidate.ConcessionFeeHeadScope == ConcessionFeeHeadScope.SelectedFeeHeads &&
				(candidate.ConcessionApplicableFeeHeadIds.Count == 0 || candidate.ConcessionApplicableFeeHeadIds.Any(x => !eligible.Contains(x))))
				result.Errors.Add("Concession eligibility must contain only concession-enabled Fee Heads in this structure.");
			if (cn != null && publishing && eligible.Count == 0) result.Errors.Add("The Concession Policy has no eligible Fee Heads in this structure.");
			if (cn == null)
			{
				candidate.ConcessionFeeHeadScope = ConcessionFeeHeadScope.EntireFeeStructure;
				candidate.ConcessionApplicableFeeHeadIds = [];
			}
			else if (candidate.ConcessionFeeHeadScope == ConcessionFeeHeadScope.EntireFeeStructure)
				candidate.ConcessionApplicableFeeHeadIds = eligible.Order().ToList();
			if (rp is { FeeHeadScope: RefundFeeHeadScope.SelectedFeeHeads } && !rp.ApplicableFeeHeadIds.Any(ids.Contains))
				(publishing ? result.Errors : result.Warnings).Add("The Refund Policy has no matching Fee Heads. Choose a compatible policy or remove the attachment before publishing.");
			foreach (var row in result.Coverage)
			{
				row.Collection = cp is { EnableLateFee: true } && (cp.ApplyLateFeeToAllFeeHeads || cp.LateFeeApplyOnFeeHeads.Contains(row.FeeHeadId)) ? "Late fee applies" : "No late fee";
				row.Concession = cn != null && candidate.ConcessionApplicableFeeHeadIds.Contains(row.FeeHeadId) ? "Eligible on approval" : "Not eligible";
				if (pp != null)
				{
					var recurring = candidate.FeeHeads.Any(line => line.FeeHeadId == row.FeeHeadId && !line.IsOneTime);
					row.Proration = recurring && pp.Rules.Any(rule => rule.FeeHeadId == row.FeeHeadId)
						? "Proration rule configured" : "Full charge";
				}
				row.Refund = rp == null ? "No refund policy attached" : rp.FeeHeadScope != RefundFeeHeadScope.SelectedFeeHeads || rp.ApplicableFeeHeadIds.Contains(row.FeeHeadId) ? "Policy eligible" : "Excluded";
			}
			var unused = (cp is { ApplyLateFeeToAllFeeHeads: false } ? cp.LateFeeApplyOnFeeHeads : [])
				.Concat(rp?.ApplicableFeeHeadIds ?? []).Distinct().Except(ids).Count();
			if (unused > 0) result.Warnings.Add($"{unused} policy Fee Head(s) are absent from this structure and will not create charges.");
			if (cp is { EnableLateFee: true, ApplyLateFeeToAllFeeHeads: false } && !cp.LateFeeApplyOnFeeHeads.Any(ids.Contains))
				result.Warnings.Add("No late-fee heads overlap. No late fee applies; Collection Policy channel controls remain attached.");
		}
		catch (JsonException) { result.Errors.Add("A policy snapshot cannot be read. Repair the policy version before publishing."); }
		return result;
	}

	private async Task<List<FinancePolicyVersion>> ActivePolicyVersionsAsync(Guid yearId, Guid[]? requestedPolicyIds = null)
	{
		if (requestedPolicyIds is { Length: 0 }) return [];
		var collectionQuery = (await collectionPolicyRepository.GetQueryableAsync()).Where(x => x.AcademicYearId == yearId && x.Status == CollectionPolicyStatus.Active);
		var concessionQuery = (await concessionPolicyRepository.GetQueryableAsync()).Where(x => x.AcademicYearId == yearId && x.Status == ConcessionPolicyStatus.Active);
		var refundQuery = (await refundPolicyRepository.GetQueryableAsync()).Where(x => x.AcademicYearId == yearId && x.Status == RefundPolicyStatus.Active);
		var prorationQuery = (await prorationPolicyRepository.GetQueryableAsync()).Where(x => x.AcademicYearId == yearId && x.Status == ProrationPolicyStatus.Active);
		if (requestedPolicyIds != null)
		{
			collectionQuery = collectionQuery.Where(x => Enumerable.Contains(requestedPolicyIds, x.Id));
			concessionQuery = concessionQuery.Where(x => Enumerable.Contains(requestedPolicyIds, x.Id));
			refundQuery = refundQuery.Where(x => Enumerable.Contains(requestedPolicyIds, x.Id));
			prorationQuery = prorationQuery.Where(x => Enumerable.Contains(requestedPolicyIds, x.Id));
		}
		var collection = await AsyncExecuter.ToListAsync(collectionQuery.Select(x => x.Id));
		var concession = await AsyncExecuter.ToListAsync(concessionQuery.Select(x => x.Id));
		var refund = await AsyncExecuter.ToListAsync(refundQuery.Select(x => x.Id));
		var proration = await AsyncExecuter.ToListAsync(prorationQuery.Select(x => x.Id));
		return await financePolicyVersionRepository.GetListAsync(x => x.AcademicYearId == yearId && x.Status == "Active" &&
			(x.PolicyType == "collection" && collection.Contains(x.PolicyId) || x.PolicyType == "concession" && concession.Contains(x.PolicyId) ||
			 x.PolicyType == "refund" && refund.Contains(x.PolicyId) || x.PolicyType == "proration" && proration.Contains(x.PolicyId)));
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add)]
	public async Task<CollectionPolicyAttachmentImpactResponse> ValidateCollectionPolicyAttachmentAsync(CollectionPolicyAttachmentImpactRequest input)
	{
		var metadata = await GetMetadataReferenceAsync(input.FeeStructureMetadataId);
		await scopeAccess.EnsureCurrentUserCanAccessAsync(new StructureScope(metadata.AcademicYearId, metadata.AcademicBoardId, metadata.AcademicMediumId, null, null));
		var headIds = input.FeeHeadIds.Distinct().ToList();
		var heads = await feeHeadRepository.GetListAsync(x => headIds.Contains(x.Id));
		if (heads.Count != headIds.Count || heads.Any(x => !x.IsActive || x.AcademicYearId != metadata.AcademicYearId))
			throw new BusinessException(CollectionPolicyErrorCodes.InvalidFeeHeadReference);
		var versions = await ActivePolicyVersionsAsync(metadata.AcademicYearId!.Value, [input.CollectionPolicyId]);
		var version = versions.Where(x => x.PolicyType == "collection" && x.PolicyId == input.CollectionPolicyId).OrderByDescending(x => x.VersionNumber).FirstOrDefault()
			?? throw new BusinessException(CollectionPolicyErrorCodes.PolicyNotActive);
		var policy = CollectionPolicySnapshot.Deserialize(version.SnapshotJson);
		var ids = input.FeeHeadIds.Distinct().ToList();
		var coveredIds = !policy.EnableLateFee ? new List<Guid>() : policy.ApplyLateFeeToAllFeeHeads
			? ids : ids.Intersect(policy.LateFeeApplyOnFeeHeads).ToList();
		var result = new CollectionPolicyAttachmentImpactResponse
		{
			PolicyId = version.PolicyId, PolicyVersionId = version.Id, PolicyName = version.PolicyName, PolicyCode = policy.PolicyCode, IsAttachable = true,
			CoveredLateFeeHeadIds = coveredIds, StructureHeadsWithoutLateFee = ids.Except(coveredIds).ToList(),
			PolicyLateFeeHeadsNotInStructure = policy.ApplyLateFeeToAllFeeHeads ? [] : policy.LateFeeApplyOnFeeHeads.Except(ids).ToList(),
		};
		if (policy.EnableLateFee && !policy.ApplyLateFeeToAllFeeHeads && result.CoveredLateFeeHeadIds.Count == 0) result.Warnings.Add("No late fee will be charged: no policy late-fee heads overlap this structure.");
		if (result.PolicyLateFeeHeadsNotInStructure.Count > 0) result.Warnings.Add("Some policy Fee Heads are absent from this structure.");
		return result;
	}
}
