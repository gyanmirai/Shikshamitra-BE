using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.Managers;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms.Services;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures.Dtos;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using System;
using ShikshaMitra.Finance.Audit;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Volo.Abp.Data;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;

namespace ShikshaMitra.Finance.Fees.Settings;

[Authorize]
[RemoteService(false)]
public partial class FeeStructureAppService : ApplicationService, IFeeStructureAppService
{
	private readonly IRepository<FeeStructure, Guid> feeStructureRepository;
	private readonly IRepository<FeeStructureMetadata, Guid> feeStructureMetadataRepository;
	private readonly IStandardRepository standardRepository;
	private readonly IAcademicYearRepository academicYearRepository;
	private readonly IRepository<PaymentTerm, Guid> paymentTermRepository;
	private readonly IRepository<FeeHead, Guid> feeHeadRepository;
	private readonly IRepository<ConcessionPolicy, Guid> concessionPolicyRepository;
	private readonly IRepository<RefundPolicy, Guid> refundPolicyRepository;
	private readonly IRepository<ProrationPolicy, Guid> prorationPolicyRepository;
	private readonly IRepository<CollectionPolicy, Guid> collectionPolicyRepository;
	private readonly IRepository<FinancePolicyVersion, Guid> financePolicyVersionRepository;
	private readonly IRepository<EducationBoard, Guid> boardRepository;
	private readonly IRepository<StudentFeeStructure, Guid> studentStructureRepository;
	private readonly IDataFilter dataFilter;
	private readonly IFinanceAcademicScopeAccessService scopeAccess;
	private readonly FeeHeadAccountingManager accountingManager;
	private readonly PaymentTermScheduleResolver scheduleResolver;
	private readonly IFeeStructureRevisionLock revisionLock;

	public FeeStructureAppService(
		IRepository<FeeStructure, Guid> feeStructureRepository,
		IRepository<FeeStructureMetadata, Guid> feeStructureMetadataRepository,
		IStandardRepository standardRepository,
		IAcademicYearRepository academicYearRepository,
		IRepository<PaymentTerm, Guid> paymentTermRepository,
		IRepository<FeeHead, Guid> feeHeadRepository,
		IRepository<ConcessionPolicy, Guid> concessionPolicyRepository,
		IRepository<RefundPolicy, Guid> refundPolicyRepository,
		IRepository<ProrationPolicy, Guid> prorationPolicyRepository,
		IRepository<CollectionPolicy, Guid> collectionPolicyRepository,
		IRepository<FinancePolicyVersion, Guid> financePolicyVersionRepository,
		IRepository<EducationMediumStage, Guid> stageRepository,
		IRepository<EducationMedium, Guid> mediumRepository,
		IRepository<EducationBoard, Guid> boardRepository,
		IRepository<StudentFeeStructure, Guid> studentStructureRepository,
		IDataFilter dataFilter,
		IFinanceAcademicScopeAccessService scopeAccess,
		FeeHeadAccountingManager accountingManager,
		PaymentTermScheduleResolver scheduleResolver,
		IFeeStructureRevisionLock revisionLock
	)
	{
		this.feeStructureRepository = feeStructureRepository;
		this.feeStructureMetadataRepository = feeStructureMetadataRepository;
		this.standardRepository = standardRepository;
		this.academicYearRepository = academicYearRepository;
		this.paymentTermRepository = paymentTermRepository;
		this.feeHeadRepository = feeHeadRepository;
		this.concessionPolicyRepository = concessionPolicyRepository;
		this.refundPolicyRepository = refundPolicyRepository;
		this.prorationPolicyRepository = prorationPolicyRepository;
		this.collectionPolicyRepository = collectionPolicyRepository;
		this.financePolicyVersionRepository = financePolicyVersionRepository;
		_ = stageRepository;
		_ = mediumRepository;
		this.boardRepository = boardRepository;
		this.studentStructureRepository = studentStructureRepository;
		this.dataFilter = dataFilter;
		this.scopeAccess = scopeAccess;
		this.accountingManager = accountingManager;
		this.scheduleResolver = scheduleResolver;
		this.revisionLock = revisionLock;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public async Task<FeeStructureCreateResponse> CreateAsync(Guid feeStructureMetadataId, StandardFeeStructureSaveRequest input)
	{
		var candidate = JsonSerializer.Deserialize<StandardFeeStructureRequest>(JsonSerializer.Serialize(input.StandardFeeStructures))
			?? throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration);
		var requestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(input))));
		if (input.RequestId.HasValue)
		{
			if (input.RequestId == Guid.Empty) throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration);
			var existing = await feeStructureRepository.FindAsync(input.RequestId.Value);
			if (existing != null)
			{
				await EnsureStandardScopeAsync(existing.StandardId);
				if (existing.FeeStructureMetadataId != feeStructureMetadataId || existing.GetProperty<string>("CreationRequestHash") != requestHash)
					throw new BusinessException(FeeStructureErrorCodes.ConcurrencyConflict);
				return await MapAsync(existing);
			}
		}
		ThrowIfInvalid(await ValidateCandidateAsync(feeStructureMetadataId, input.StandardId, candidate, null, !candidate.SaveAsDraft));
		await CheckAttachmentsAsync(candidate, null);
		await revisionLock.AcquireClassDefaultAsync(input.StandardId);
		await EnsureUniqueNameAsync(input.StandardId, candidate.Name);
		var entity = new FeeStructure(input.RequestId ?? GuidGenerator.Create(), CurrentTenant.Id, feeStructureMetadataId, input.StandardId, candidate.Name.Trim());
		entity.SetProperty("CreationRequestHash", requestHash);
		ApplyCandidate(entity, candidate);
		await feeStructureRepository.InsertAsync(entity, autoSave: true);
		return await MapAsync(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public async Task<FeeStructureCreateResponse> UpdateAsync(Guid id, StandardFeeStructureRequest input)
	{
		var entity = await GetScopedAsync(id);
		entity.EnsureNotLocked();
		await EnsureUnusedAsync(entity.Id);
		EnsureStamp(entity, input.ConcurrencyStamp);
		ThrowIfInvalid(await ValidateCandidateAsync(entity.FeeStructureMetadataId, entity.StandardId, input, entity, !input.SaveAsDraft));
		await CheckAttachmentsAsync(input, entity);
		await revisionLock.AcquireClassDefaultAsync(entity.StandardId);
		await EnsureUniqueNameAsync(entity.StandardId, input.Name, entity.Id, entity.RevisionRootId);
		await EnsureRevisionFeeHeadsChangedAsync(entity, input);
		ApplyCandidate(entity, input);
		await feeStructureRepository.UpdateAsync(entity, autoSave: true);
		return await MapAsync(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Delete)]
	public async Task DeleteAsync(Guid id)
	{
		var entity = await GetScopedAsync(id);
		entity.EnsureNotLocked();
		if (await IsUsedAsync(entity.Id))
			throw new BusinessException(FeeStructureErrorCodes.CannotDeleteInUse);
		await feeStructureRepository.DeleteAsync(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
	public async Task<StandardFeeStructureResponse> GetByStandardAsync(Guid standardId)
	{
		var scope = await EnsureStandardScopeAsync(standardId);
		var entities = await feeStructureRepository.GetListAsync(x => x.StandardId == standardId);
		var context = await LoadMappingContextAsync(entities);
		var result = new StandardFeeStructureResponse { StandardId = standardId, StandardName = scope.Name!, StandardFeeStructures = [] };
		foreach (var entity in entities.OrderBy(x => x.CreationTime)) result.StandardFeeStructures.Add(await MapAsync(entity, context));
		return result;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public async Task LockAsync(Guid id)
	{
		var standardId = await AsyncExecuter.SingleOrDefaultAsync((await feeStructureRepository.GetQueryableAsync())
			.Where(structure => structure.Id == id).Select(structure => (Guid?)structure.StandardId))
			?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(FeeStructure), id);
		await EnsureStandardScopeAsync(standardId);
		throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration)
			.WithData("Errors", new[] { "Review this structure and use Publish with its concurrency stamp." });
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public async Task<FeeStructureCreateResponse> PublishAsync(Guid id, FeeStructurePublishRequest input)
	{
		var entity = await GetScopedAsync(id);
		if (entity.IsLocked) return await MapAsync(entity);
		await revisionLock.AcquireClassDefaultAsync(entity.StandardId);
		await revisionLock.AcquireAsync(entity.RevisionRootId);
		EnsureStamp(entity, input.ConcurrencyStamp);
		await EnsureUnusedAsync(entity.Id);
		var candidate = ToRequest(entity);
		if (entity.PreviousRevisionId.HasValue)
			await EnsureUniqueNameAsync(entity.StandardId, candidate.Name, entity.Id, entity.RevisionRootId);
		var review = await ValidateCandidateAsync(entity.FeeStructureMetadataId, entity.StandardId, candidate, entity, true);
		ThrowIfInvalid(review);
		await EnsureRevisionFeeHeadsChangedAsync(entity, candidate);
		await CheckAttachmentsAsync(candidate, entity);
		var classDefault = await ClassDefaults.FindAsync(entity.StandardId);
		var existingDefaultId = await ReadEffectiveDefaultIdAsync(entity.StandardId, classDefault?.FeeStructureId);
		ApplyCandidate(entity, candidate);
		var replacesDefault = existingDefaultId.HasValue && existingDefaultId == entity.PreviousRevisionId;
		if (!replacesDefault && entity.PreviousRevisionId.HasValue && existingDefaultId is { } defaultId)
		{
			var existingDefault = await feeStructureRepository.GetAsync(defaultId);
			replacesDefault = PublishedFeeStructureSelection.SameNamedSeries(existingDefault, entity) &&
				existingDefault.RevisionNumber < entity.RevisionNumber;
		}
		entity.SetProperty("PublicationReview", JsonSerializer.Serialize(review));
		entity.Lock();
		await feeStructureRepository.UpdateAsync(entity, autoSave: true);
		if (replacesDefault || classDefault?.FeeStructureId == null)
		{
			using var untrackedPublication = feeStructureRepository.DisableTracking();
			var defaultStructure = !replacesDefault && existingDefaultId.HasValue
				? await feeStructureRepository.GetAsync(existingDefaultId.Value)
				: entity;
			await SaveClassDefaultAsync(classDefault, defaultStructure);
		}
		var metadata = await GetMetadataReferenceAsync(entity.FeeStructureMetadataId);
		await LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(metadata.AcademicYearId,
			FinanceAuditEntityTypes.FeeStructure, entity.Id, entity.Name, FinanceAuditActions.Approve, "Fee structure published.",
			context: replacesDefault ? new { PreviousDefaultId = existingDefaultId, ClassDefaultId = entity.Id } : null);
		return await MapAsync(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add)]
	public async Task<FeeStructureCreateResponse> CreateRevisionAsync(Guid id, FeeStructureRevisionRequest input)
	{
		if (input.RequestId == Guid.Empty) throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration);
		// Referencing a published parent must not make EF's relationship fixup mark its aggregate modified.
		using var untrackedHistory = feeStructureRepository.DisableTracking();
		var previous = await GetScopedAsync(id);
		if (!previous.IsLocked) throw new BusinessException(FeeStructureErrorCodes.RevisionRequiresPublication);
		await revisionLock.AcquireAsync(previous.RevisionRootId);
		var requestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
			JsonSerializer.Serialize(new { SourceId = id, input.ConcurrencyStamp }))));
		if (input.RequestId.HasValue)
		{
			FeeStructure? existing;
			using (dataFilter.Disable<ISoftDelete>())
				existing = await feeStructureRepository.FindAsync(input.RequestId.Value);
			if (existing != null)
			{
				await EnsureStandardScopeAsync(existing.StandardId);
				if (existing.IsDeleted || existing.PreviousRevisionId != id ||
					existing.RevisionRootId != previous.RevisionRootId ||
					existing.GetProperty<string>("RevisionRequestHash") != requestHash)
					throw new BusinessException(FeeStructureErrorCodes.ConcurrencyConflict);
				return await MapAsync(existing);
			}
		}
		EnsureStamp(previous, input.ConcurrencyStamp);
		int nextRevisionNumber;
		using (dataFilter.Disable<ISoftDelete>())
		{
			var revisionNumbers = (await feeStructureRepository.GetQueryableAsync())
				.Where(x => x.RevisionRootId == previous.RevisionRootId).Select(x => x.RevisionNumber);
			nextRevisionNumber = await AsyncExecuter.MaxAsync(revisionNumbers) + 1;
		}
		var candidate = ToRequest(previous);
		await CheckAttachmentsAsync(candidate, null);
		var entity = new FeeStructure(input.RequestId ?? GuidGenerator.Create(), CurrentTenant.Id, previous.FeeStructureMetadataId, previous.StandardId, previous.Name);
		entity.SetRevision(previous, nextRevisionNumber);
		entity.SetProperty("RevisionRequestHash", requestHash);
		foreach (var line in candidate.FeeHeads) line.Id = null;
		ApplyCandidate(entity, candidate);
		await feeStructureRepository.InsertAsync(entity, autoSave: true);
		return await MapAsync(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
	public async Task<FeeStructurePreviewDto> PreviewAsync(FeeStructurePreviewRequest input)
	{
		var current = input.StructureId.HasValue ? await GetScopedAsync(input.StructureId.Value) : null;
		if (current != null && (current.StandardId != input.StandardId || current.FeeStructureMetadataId != input.FeeStructureMetadataId))
			throw new BusinessException(FeeStructureErrorCodes.ScopeMismatch);
		var review = await ValidateCandidateAsync(input.FeeStructureMetadataId, input.StandardId, input.StandardFeeStructures, current, true);
		if (current is { IsLocked: false, PreviousRevisionId: not null } && review.Errors.Count == 0)
		{
			try
			{
				await EnsureUniqueNameAsync(current.StandardId, input.StandardFeeStructures.Name, current.Id, current.RevisionRootId);
				await EnsureRevisionFeeHeadsChangedAsync(current, input.StandardFeeStructures);
			}
			catch (BusinessException error) when (error.Code == FeeStructureErrorCodes.DuplicateName)
			{
				review.Errors.Add("A Fee Structure with this name already exists in this class. Choose a different name.");
			}
			catch (BusinessException error) when (error.Code == FeeStructureErrorCodes.UnchangedRevisionFeeHeads)
			{
				review.Errors.Add(UnchangedRevisionFeeHeadsMessage);
			}
		}
		return review;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.View)]
	public async Task<List<AcademicYearMonthItem>> GetMonthsByAcademicYearAsync(Guid academicYearId)
	{
		var year = await academicYearRepository.GetAsync(academicYearId);
		var scope = await scopeAccess.GetCurrentUserScopeAsync();
		scopeAccess.EnsureHasAnyAccess(scope);
		if (!scope.IsAdmin && !scope.HasWildcardAcademicYear && !scope.AcademicYearIds.Contains(academicYearId))
			throw new BusinessException(FeeStructureErrorCodes.ScopeMismatch);
		var result = new List<AcademicYearMonthItem>();
		for (var cursor = new DateTime(year.StartDate.Year, year.StartDate.Month, 1); cursor <= year.EndDate; cursor = cursor.AddMonths(1))
			result.Add(new AcademicYearMonthItem { Month = (MonthEnum)(cursor.Month - 1), Year = cursor.Year });
		return result;
	}

	private static void EnsureStamp(FeeStructure entity, string? stamp)
	{
		if (string.IsNullOrWhiteSpace(stamp) || stamp != entity.ConcurrencyStamp)
			throw new BusinessException(FeeStructureErrorCodes.ConcurrencyConflict);
	}
	private async Task EnsureUnusedAsync(Guid id)
	{
		if (await IsUsedAsync(id))
			throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration)
				.WithData("Errors", new[] { "This structure is already referenced by student fees. Its configuration must remain unchanged." });
	}
	private async Task<bool> IsUsedAsync(Guid id)
	{
		using var historicalReferences = dataFilter.Disable<ISoftDelete>();
		return await studentStructureRepository.AnyAsync(x => x.FeeStructureStandardId == id);
	}
	private static void ThrowIfInvalid(FeeStructurePreviewDto preview)
	{
		if (!preview.IsReady) throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration).WithData("Errors", preview.Errors);
	}

}
