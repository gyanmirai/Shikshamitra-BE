using System;

using System.Collections.Generic;

using System.Linq;

using System.Threading.Tasks;

using Microsoft.AspNetCore.Authorization;

using ShikshaMitra.Constants.Permissions;

using ShikshaMitra.Domain.Finance.Fees.Settings;

using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms.Services;

using ShikshaMitra.Domain.Finance.Policies;

using ShikshaMitra.Finance.Fees.Settings.FeeStructures;

using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;

using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;

using ShikshaMitra.Finance.Fees.Settings.PaymentTerms.Dtos;

using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;

using Volo.Abp;

using Volo.Abp.Domain.Repositories;

using Volo.Abp.Data;

using System.Text.Json;



namespace ShikshaMitra.Finance.Fees.Settings;



public partial class FeeStructureAppService

{

	private sealed record StructureScope(Guid? AcademicYearId, Guid? EducationBoardId, Guid? EducationMediumId,

		Guid? EducationMediumStageId, Guid? StandardId, Guid? DivisionId = null, string? Name = null) : IUserScopedEntity;



	private async Task<StructureScope> EnsureStandardScopeAsync(Guid id)

	{

		// A bounded scalar projection avoids recursive academic includes and keeps the prepared query shape identical.

		var scope = (await AsyncExecuter.ToListAsync(StandardScopeQuery(await standardRepository.GetQueryableAsync(), id))).SingleOrDefault()

			?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(ShikshaMitra.TenantSettings.Standards.Standard), id);

		await scopeAccess.EnsureCurrentUserCanAccessAsync(scope);

		return scope;

	}

	private static IQueryable<StructureScope> StandardScopeQuery(IQueryable<Standard> standards, Guid standardId) =>
		standards.Where(x => x.Id == standardId).Take(2).Select(x => new StructureScope(
			x.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId,
			x.EducationMediumStage.EducationMedium.EducationBoardId,
			x.EducationMediumStage.EducationMediumId, x.EducationMediumStageId, x.Id, null, x.Name));



	private sealed record MetadataReference(Guid? AcademicYearId, Guid? AcademicBoardId, Guid? AcademicMediumId);

	private async Task<MetadataReference> GetMetadataReferenceAsync(Guid id) =>

		await AsyncExecuter.SingleOrDefaultAsync((await feeStructureMetadataRepository.GetQueryableAsync())

			.Where(x => x.Id == id).Select(x => new MetadataReference(x.AcademicYearId, x.AcademicBoardId, x.AcademicMediumId)))

		?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(FeeStructureMetadata), id);



	private sealed record BoardCalendar(Guid Id, DateTime StartDate, DateTime EndDate);

	private async Task<BoardCalendar> GetBoardCalendarAsync(Guid id)
	{

		var board = await AsyncExecuter.SingleOrDefaultAsync((await boardRepository.GetQueryableAsync())

			.Where(x => x.Id == id).Select(x => new BoardCalendar(x.Id, x.StartDate, x.EndDate)))

		?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(ShikshaMitra.TenantSettings.EducationBoards.EducationBoard), id);
		return board with
		{
			StartDate = EducationBoardCalendarDate.FromStored(board.StartDate),
			EndDate = EducationBoardCalendarDate.FromStored(board.EndDate)
		};
	}



	private async Task<FeeStructure> GetScopedAsync(Guid id)

	{

		var entity = await feeStructureRepository.GetAsync(id);

		await EnsureStandardScopeAsync(entity.StandardId);

		return entity;

	}



	private async Task EnsureUniqueNameAsync(Guid standardId, string name, Guid? exceptId = null, Guid? revisionRootId = null)

	{

		var normalized = name.Trim().ToUpperInvariant();

		if (await feeStructureRepository.AnyAsync(x =>

			x.StandardId == standardId && x.Id != exceptId && x.NormalizedName == normalized &&
			(!revisionRootId.HasValue || x.RevisionRootId != revisionRootId.Value)))

			throw new BusinessException(FeeStructureErrorCodes.DuplicateName);

	}



	private async Task CheckAttachmentsAsync(StandardFeeStructureRequest input, FeeStructure? old)

	{

		if (input.CollectionPolicyId != old?.CollectionPolicyId || input.CollectionPolicyVersionId != old?.CollectionPolicyVersionId)

			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add);

		if (input.RefundPolicyId != old?.RefundPolicyId || input.RefundPolicyVersionId != old?.RefundPolicyVersionId)

			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.Add);

		if (input.ProrationPolicyVersionId != old?.GetExplicitProrationPolicyVersionId() ||
			input.ProrationPolicyId != (old?.GetExplicitProrationPolicyVersionId() == null ? null : old?.ProrationPolicyId))
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Policies_ProrationPolicy.Add);

		var newTermIds = input.FeeHeads.Where(line => line.PaymentTermId.HasValue &&
			!(old?.FeeStructureDetails.Any(detail => detail.PaymentTermId == line.PaymentTermId) ?? false))
			.Select(line => line.PaymentTermId!.Value).Distinct().ToArray();
		if (newTermIds.Length > 0 &&
			!await LazyServiceProvider.LazyGetRequiredService<IPaymentTermReferenceLock>().AcquireAsync(newTermIds))
			throw new BusinessException(FeeStructureErrorCodes.VersionMismatch);
	}



	private void ApplyCandidate(FeeStructure entity, StandardFeeStructureRequest input)

	{

		entity.ChangeName(input.Name);
		FeeStructureHeadOrder.Save(entity, input.FeeHeads.Select(line => line.FeeHeadId));

		entity.AttachCollectionPolicy(input.CollectionPolicyId, input.CollectionPolicyVersionId);

		// Concession policy is selected and version-pinned by the concession request,
		// never by the fee structure.
		entity.AttachConcessionPolicy(
			null, null, ConcessionFeeHeadScope.EntireFeeStructure, System.Array.Empty<Guid>());

		entity.AttachRefundPolicy(input.RefundPolicyId, input.RefundPolicyVersionId);
		if (input.ProrationPolicyId.HasValue || entity.GetExplicitProrationPolicyVersionId().HasValue)
			entity.AttachProrationPolicy(input.ProrationPolicyId, input.ProrationPolicyVersionId);


		foreach (var deleted in entity.FeeStructureDetails.Where(x => input.FeeHeads.All(y => y.FeeHeadId != x.FeeHeadId)).ToList())

			entity.RemoveDetail(deleted);

		foreach (var line in input.FeeHeads)

		{

			var detail = entity.FeeStructureDetails.SingleOrDefault(x => x.FeeHeadId == line.FeeHeadId);

			if (detail == null)

			{

				detail = new FeeStructureDetail(GuidGenerator.Create(), CurrentTenant.Id, entity.Id, line.FeeHeadId,

					line.Amount, line.IsOneTime, line.IsOptional, line.PayableMonth, line.PayableYear, line.IsVariable, line.MonthlyRate);

				entity.AddDetail(detail);

			}

			else detail.UpdateConfiguration(line.Amount, line.IsOneTime, line.IsOptional, line.PayableMonth, line.PayableYear, line.IsVariable, line.MonthlyRate);

			AttachSchedule(detail, line);

		}

	}



	private void AttachSchedule(FeeStructureDetail detail, FeeHeadAssignmentRequest line)

	{

		if (detail.PaymentTermId == line.PaymentTermId && detail.PaymentTermVersionId == line.PaymentTermVersionId &&

			detail.ScheduleMode == line.ScheduleMode && JsonSerializer.Serialize(detail.ScheduleOverrides.OrderBy(x => x.Sequence).Select(MapOverride)) ==

			JsonSerializer.Serialize(line.InstallmentOverrides.OrderBy(x => x.Sequence))) return;

		if (!line.PaymentTermId.HasValue || !line.PaymentTermVersionId.HasValue) { detail.DetachPaymentTerm(); return; }

		if (line.ScheduleMode == ScheduleMode.Inherited)

			detail.AttachPaymentTerm(line.PaymentTermId.Value, line.PaymentTermVersionId.Value);

		else detail.AttachPaymentTermWithOverrides(line.PaymentTermId.Value, line.PaymentTermVersionId.Value,

			line.InstallmentOverrides.Select(x => new FeeStructureDetailScheduleOverride(GuidGenerator.Create(), CurrentTenant.Id,

				detail.Id, x.SourcePaymentTermInstallmentId, x.Sequence, x.Name, x.CoverageStartDate, x.CoverageEndDate,

				x.DemandDate, x.DueDate, x.AllocationPercentage)).ToList());

	}



	private static ScheduleOverrideDto MapOverride(FeeStructureDetailScheduleOverride x) => new()

	{

		SourcePaymentTermInstallmentId = x.SourcePaymentTermInstallmentId,
		Sequence = x.Sequence,
		Name = x.Name,

		CoverageStartDate = x.CoverageStartDate,
		CoverageEndDate = x.CoverageEndDate,
		DemandDate = x.DemandDate,

		DueDate = x.DueDate,
		AllocationPercentage = x.AllocationPercentage

	};



	private static StandardFeeStructureRequest ToRequest(FeeStructure entity) => new()

	{

		Name = entity.Name,
		ConcurrencyStamp = entity.ConcurrencyStamp,
		ReceiptBookId = entity.ReceiptBookId,

		CollectionPolicyId = entity.CollectionPolicyId,
		CollectionPolicyVersionId = entity.CollectionPolicyVersionId,

		ConcessionPolicyId = entity.ConcessionPolicyId,
		ConcessionPolicyVersionId = entity.ConcessionPolicyVersionId,

		RefundPolicyId = entity.RefundPolicyId,
		RefundPolicyVersionId = entity.RefundPolicyVersionId,
		ProrationPolicyId = entity.GetExplicitProrationPolicyVersionId().HasValue ? entity.ProrationPolicyId : null,
		ProrationPolicyVersionId = entity.GetExplicitProrationPolicyVersionId(),


		ConcessionFeeHeadScope = entity.ConcessionFeeHeadScope,
		ConcessionApplicableFeeHeadIds = entity.GetConcessionApplicableFeeHeadIds().ToList(),

		FeeHeads = FeeStructureHeadOrder.Order(entity).Select(x => new FeeHeadAssignmentRequest

		{

			Id = x.Id,
			FeeHeadId = x.FeeHeadId,
			Amount = x.Amount,
			MonthlyRate = x.MonthlyRate,
			IsVariable = x.IsVariable,
			IsOneTime = x.IsOneTime,
			IsOptional = x.IsOptional,

			PayableMonth = x.PayableMonth ?? 0,
			PayableYear = x.PayableYear ?? 0,
			PaymentTermId = x.PaymentTermId,

			PaymentTermVersionId = x.PaymentTermVersionId,
			ScheduleMode = x.ScheduleMode,

			InstallmentOverrides = x.ScheduleOverrides.Select(MapOverride).ToList()

		}).ToList()

	};



	private async Task<FeeStructureCreateResponse> MapAsync(FeeStructure entity, StructureMappingContext? context = null)

	{

		var snapshotJson = entity.GetProperty<string>("PublicationReview");

		var frozen = string.IsNullOrEmpty(snapshotJson) ? null : JsonSerializer.Deserialize<FeeStructurePreviewDto>(snapshotJson);

		// The old exclusion review cannot describe today's collectible heads. Preserve
		// the stored evidence, but require a new review instead of presenting it as current.
		if (frozen?.Coverage.Any(x => x.Collection == "Admission only; excluded from Fee Collection") == true)
			frozen = null;

		// Keep retired attachment evidence out of the current configuration.
		if (frozen != null && !entity.GetExplicitProrationPolicyVersionId().HasValue)
		{
			var hadProration = frozen.PolicyLabels.Remove("proration");
			frozen.Candidate.ProrationPolicyId = null;
			frozen.Candidate.ProrationPolicyVersionId = null;
			foreach (var row in frozen.Coverage) row.Proration = null;
			frozen.Warnings.RemoveAll(x => x.Contains("proration", StringComparison.OrdinalIgnoreCase) ||
				(hadProration && x.Contains("policy Fee Head(s) are absent", StringComparison.Ordinal)));
		}
		var result = new FeeStructureCreateResponse

		{

			PublicationReview = frozen,

			Id = entity.Id,
			Name = entity.Name,
			Status = entity.IsLocked ? FeeStructureStatus.Locked : FeeStructureStatus.Unlocked,

			ConcurrencyStamp = entity.ConcurrencyStamp,
			RevisionRootId = entity.RevisionRootId,
			PreviousRevisionId = entity.PreviousRevisionId,

			RevisionNumber = entity.RevisionNumber,
			ReceiptBookId = entity.ReceiptBookId,
			CreationTime = entity.CreationTime,
			LastModificationTime = entity.LastModificationTime,

			CollectionPolicyId = entity.CollectionPolicyId,
			CollectionPolicyVersionId = entity.CollectionPolicyVersionId,

			ConcessionPolicyId = entity.ConcessionPolicyId,
			ConcessionPolicyVersionId = entity.ConcessionPolicyVersionId,

			RefundPolicyId = entity.RefundPolicyId,
			RefundPolicyVersionId = entity.RefundPolicyVersionId,
			ProrationPolicyId = entity.GetExplicitProrationPolicyVersionId().HasValue ? entity.ProrationPolicyId : null,
			ProrationPolicyVersionId = entity.GetExplicitProrationPolicyVersionId(),


			ConcessionFeeHeadScope = entity.ConcessionFeeHeadScope,
			ConcessionApplicableFeeHeadIds = entity.GetConcessionApplicableFeeHeadIds().ToList(),
			FeeHeads = []

		};

		var policyIds = new[] { entity.CollectionPolicyVersionId, entity.ConcessionPolicyVersionId, entity.RefundPolicyVersionId, entity.GetExplicitProrationPolicyVersionId() }.Where(x => x.HasValue).Select(x => x!.Value).ToList();

		context ??= await LoadMappingContextAsync([entity]);
		result.DraftAssignmentCount = context.DraftAssignmentCounts.GetValueOrDefault(entity.Id);
		result.PolicyLabels = frozen?.PolicyLabels ?? context.Policies.Values.Where(x => policyIds.Contains(x.Id))

			.ToDictionary(x => x.PolicyType, x => $"{x.PolicyName} · v{x.VersionNumber}");

		var heads = context.Heads;

		var terms = context.Terms;

		foreach (var line in FeeStructureHeadOrder.Order(entity))

		{

			heads.TryGetValue(line.FeeHeadId, out var head);

			var term = line.PaymentTermId.HasValue ? terms.GetValueOrDefault(line.PaymentTermId.Value) : null;

			var version = term?.Versions.SingleOrDefault(x => x.Id == line.PaymentTermVersionId);

			result.FeeHeads.Add(new FeeHeadAssignmentResponse

			{

				Id = line.Id,
				FeeHeadId = line.FeeHeadId,
				FeeHeadName = frozen?.Coverage.SingleOrDefault(x => x.FeeHeadId == line.FeeHeadId)?.Name ?? head?.Name ?? "Unavailable fee head",
				CategoryName = head?.CategoryName ?? "",

				Amount = line.Amount,
				MonthlyRate = line.MonthlyRate,
				IsVariable = line.IsVariable,
				IsOneTime = line.IsOneTime,
				IsOptional = line.IsOptional,
				PayableMonth = line.PayableMonth,
				PayableYear = line.PayableYear,

				PaymentTermId = line.PaymentTermId,
				PaymentTermVersionId = line.PaymentTermVersionId,
				PaymentTermName = frozen?.Schedules.SingleOrDefault(x => x.FeeHeadId == line.FeeHeadId)?.PaymentTermName ?? term?.Name,

				PaymentTermVersionNumber = version?.VersionNumber,
				HasNewVersionAvailable = term?.Versions.Where(x => x.Status == PaymentTermVersionStatus.Published).OrderByDescending(x => x.VersionNumber).FirstOrDefault() is { } latest && version != null && latest.VersionNumber > version.VersionNumber,

				ScheduleMode = line.ScheduleMode,
				IsScheduleLocked = entity.IsLocked,
				InstallmentOverrides = line.ScheduleOverrides.Select(MapOverride).ToList()

			});

		}

		return result;

	}

}

