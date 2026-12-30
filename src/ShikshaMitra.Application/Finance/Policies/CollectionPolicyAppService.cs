using ShikshaMitra.Finance;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using System;
using ShikshaMitra.Finance.Audit;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Uow;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Timing;
using ShikshaMitra.TenantSettings.AcademicYears;

namespace ShikshaMitra.Domain.Finance.Policies;

[RemoteService(false)]
[Authorize]
public class CollectionPolicyAppService(
	IRepository<CollectionPolicy, Guid> repository,
	IRepository<FeeStructure, Guid> feeStructureRepository,
	IRepository<FinancePolicyVersion, Guid> versionRepository)
	: ApplicationService, ICollectionPolicyAppService
{
	private IRepository<StudentFeePolicyOverride, Guid> OverrideRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<StudentFeePolicyOverride, Guid>>();
	private IRepository<IdentityUser, Guid> UserRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<IdentityUser, Guid>>();
	private IRepository<FeeHead, Guid> FeeHeadRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<FeeHead, Guid>>();
	private IRepository<FeeCategory, Guid> FeeCategoryRepository => LazyServiceProvider.LazyGetRequiredService<IRepository<FeeCategory, Guid>>();
	private IAcademicYearRepository AcademicYearRepository => LazyServiceProvider.LazyGetRequiredService<IAcademicYearRepository>();
	private LateFeeCalculationService LateFeeCalculation => LazyServiceProvider.LazyGetRequiredService<LateFeeCalculationService>();
	private ExceptionWindowResolver ExceptionWindows => LazyServiceProvider.LazyGetRequiredService<ExceptionWindowResolver>();
	private FinanceRoutingManager Routing => LazyServiceProvider.LazyGetRequiredService<FinanceRoutingManager>();
	private ITransactionCategoryReferenceLock ReferenceLock => LazyServiceProvider.LazyGetRequiredService<ITransactionCategoryReferenceLock>();
	private FinanceScopeAccessService ScopeAccess => LazyServiceProvider.LazyGetRequiredService<FinanceScopeAccessService>();
	private IClock PolicyClock => LazyServiceProvider.LazyGetRequiredService<IClock>();

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.View)]
	public async Task<PagedResultDto<CollectionPolicyDto>> GetListAsync(CollectionPolicyListRequestDto input)
	{
		using var tracking = repository.DisableTracking();
		var query = await repository.GetQueryableAsync();
		query = query.Where(x => x.AcademicYearId == input.AcademicYearId);
		if (!input.IncludeArchived &&
			!string.Equals(input.Status?.Trim(), "Archived", StringComparison.OrdinalIgnoreCase))
		{
			query = query.Where(x => x.Status != CollectionPolicyStatus.Archived);
		}

		if (!string.IsNullOrWhiteSpace(input.Status))
		{
			var status = CollectionPolicyMapping.ParseStatus(input.Status);
			query = query.Where(x => x.Status == status);
		}

		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLower();
			query = query.Where(x => x.PolicyName.ToLower().Contains(search));
		}
		if (!string.IsNullOrWhiteSpace(input.PolicyNameFilter))
		{
			var name = input.PolicyNameFilter.Trim().ToLower();
			query = input.PolicyNameOperator?.ToLowerInvariant() switch
			{
				"equals" => query.Where(x => x.PolicyName.ToLower() == name),
				"startswith" => query.Where(x => x.PolicyName.ToLower().StartsWith(name)),
				"endswith" => query.Where(x => x.PolicyName.ToLower().EndsWith(name)),
				_ => query.Where(x => x.PolicyName.ToLower().Contains(name))
			};
		}
		if (input.EnableLateFee.HasValue)
			query = query.Where(x => x.EnableLateFee == input.EnableLateFee.Value);
		if (Enum.TryParse<LateFeeCalculationType>(input.LateFeeType, true, out var lateFeeType) &&
			Enum.IsDefined(lateFeeType))
			query = query.Where(x => x.LateFeeType == lateFeeType);
		if (input.GraceDaysValue.HasValue)
		{
			var days = input.GraceDaysValue.Value;
			var max = input.GraceDaysMax ?? days;
			query = input.GraceDaysOperator?.ToLowerInvariant() switch
			{
				"greaterthan" => query.Where(x => x.GracePeriodDays > days),
				"lessthan" => query.Where(x => x.GracePeriodDays < days),
				"between" => query.Where(x => x.GracePeriodDays >= days && x.GracePeriodDays <= max),
				_ => query.Where(x => x.GracePeriodDays == days)
			};
		}
		if (input.AllowOnlineCollection.HasValue)
			query = query.Where(x => x.AllowOnlineCollection == input.AllowOnlineCollection.Value);
		if (input.UpdatedAt.HasValue && input.UpdatedAtEnd.HasValue)
		{
			var start = input.UpdatedAt.Value;
			var end = input.UpdatedAtEnd.Value;
			query = input.UpdatedAtOperator?.ToLowerInvariant() switch
			{
				"after" => query.Where(x => (x.LastModificationTime ?? x.CreationTime) >= start),
				"before" => query.Where(x => (x.LastModificationTime ?? x.CreationTime) < end),
				_ => query.Where(x => (x.LastModificationTime ?? x.CreationTime) >= start &&
					(x.LastModificationTime ?? x.CreationTime) < end)
			};
		}

		var total = await AsyncExecuter.CountAsync(query);
		if (input.SkipCount >= total)
			return new PagedResultDto<CollectionPolicyDto>(total, []);
		var sortParts = input.Sorting?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
		var sortColumn = sortParts.Length > 0 ? sortParts[0].ToLowerInvariant() : string.Empty;
		var descending = sortParts.Length > 1 && sortParts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
		var sorted = sortColumn switch
		{
			"policyname" => descending ? query.OrderByDescending(x => x.PolicyName) : query.OrderBy(x => x.PolicyName),
			"enablelatefee" => descending ? query.OrderByDescending(x => x.EnableLateFee) : query.OrderBy(x => x.EnableLateFee),
			"latefeetype" => descending
				? query.OrderByDescending(x => x.LateFeeType == LateFeeCalculationType.Compound ? 0 :
					x.LateFeeType == LateFeeCalculationType.Flat ? 1 :
						x.LateFeeType == LateFeeCalculationType.PerDay ? 2 :
							x.LateFeeType == LateFeeCalculationType.PerMonth ? 3 :
								x.LateFeeType == LateFeeCalculationType.PerWeek ? 4 :
									x.LateFeeType == LateFeeCalculationType.Percentage ? 5 : 6)
				: query.OrderBy(x => x.LateFeeType == LateFeeCalculationType.Compound ? 0 :
					x.LateFeeType == LateFeeCalculationType.Flat ? 1 :
						x.LateFeeType == LateFeeCalculationType.PerDay ? 2 :
							x.LateFeeType == LateFeeCalculationType.PerMonth ? 3 :
								x.LateFeeType == LateFeeCalculationType.PerWeek ? 4 :
									x.LateFeeType == LateFeeCalculationType.Percentage ? 5 : 6),
			"graceperioddays" => descending ? query.OrderByDescending(x => x.GracePeriodDays) : query.OrderBy(x => x.GracePeriodDays),
			"allowonlinecollection" => descending ? query.OrderByDescending(x => x.AllowOnlineCollection) : query.OrderBy(x => x.AllowOnlineCollection),
			"updatedat" => descending ? query.OrderByDescending(x => x.LastModificationTime ?? x.CreationTime) : query.OrderBy(x => x.LastModificationTime ?? x.CreationTime),
			"status" => descending ? query.OrderByDescending(x => x.Status) : query.OrderBy(x => x.Status),
			_ => query.OrderByDescending(x => x.IsDefault).ThenByDescending(x => x.CreationTime)
		};
		var items = await ReadPoliciesAsync(sorted
			.ThenBy(x => x.Id)
			.Skip(input.SkipCount)
			.Take(input.MaxResultCount <= 0 ? 50 : input.MaxResultCount));
		return new PagedResultDto<CollectionPolicyDto>(total, items);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.View)]
	public async Task<CollectionPolicyDto> GetAsync(Guid id)
	{
		using var tracking = repository.DisableTracking();
		var items = await ReadPoliciesAsync((await repository.GetQueryableAsync()).Where(x => x.Id == id));
		return items.SingleOrDefault() ?? throw PolicyNotFound(id);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add)]
	[UnitOfWork(isTransactional: true)]
	public async Task<CollectionPolicyDto> CreateAsync(CreateUpdateCollectionPolicyDto input)
	{
		var model = await BuildValidatedModelAsync(input);
		if (model.Status == CollectionPolicyStatus.Active &&
			!await HasActiveDefaultAsync(input.AcademicYearId))
			model = model with { IsDefault = true };
		if (model.Status == CollectionPolicyStatus.Active)
		{
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add);
		}
		await EnsureUniqueAsync(input.AcademicYearId, input.PolicyName, input.PolicyCode, null);
		if (model.IsDefault)
			await ReplaceExistingDefaultAsync(input.AcademicYearId, null, input.PolicyName, input.ChangeReason);

		var entity = new CollectionPolicy(GuidGenerator.Create(), CurrentTenant.Id, input.AcademicYearId, model);
		await repository.InsertAsync(entity);
		await WriteVersionAsync(entity, "created");
		return CollectionPolicyMapping.ToDto(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add)]
	public async Task<FinancePolicyVersionImpactDto> GetVersionImpactAsync(Guid id)
	{
		var entity = await AsyncExecuter.SingleOrDefaultAsync((await repository.GetQueryableAsync())
			.Where(x => x.Id == id).Select(x => new { x.AcademicYearId, x.Version }))
			?? throw PolicyNotFound(id);
		return await LazyServiceProvider.LazyGetRequiredService<FinancePolicyVersionUses>()
			.PreviewAsync("collection", id, entity.AcademicYearId, entity.Version);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add)]
	[UnitOfWork(isTransactional: true)]
	public async Task<CollectionPolicyDto> UpdateAsync(Guid id, CreateUpdateCollectionPolicyDto input)
	{
		var entity = await GetEntityOrThrowAsync(id);
		var adoptVersion = input.UpdateDraftUses || input.UpdateExistingUses;
		FinancePolicyVersionUses.CheckExpectedVersion(input.ExpectedPolicyVersion, entity.Version, adoptVersion,
			ShikshaMitra.Finance.Fees.Settings.FeeStructures.FeeStructureErrorCodes.ConcurrencyConflict);

		if (entity.AcademicYearId != input.AcademicYearId)
		{
			throw new BusinessException(CollectionPolicyErrorCodes.AcademicYearCannotChange);
		}

		var model = await BuildValidatedModelAsync(input);
		if (entity.Status == CollectionPolicyStatus.Archived)
		{
			throw new BusinessException(CollectionPolicyErrorCodes.ArchivedPolicyNotEditable);
		}
		if (input.AllocationBasis is null) model = model with { AllocationBasis = entity.AllocationBasis };
		if (input.ReceiptGrouping is null) model = model with { ReceiptGrouping = entity.ReceiptGrouping };
		if (entity.Status == CollectionPolicyStatus.Active && model.Status == CollectionPolicyStatus.Draft &&
			await feeStructureRepository.AnyAsync(x => x.CollectionPolicyId == id))
		{
			throw new BusinessException(CollectionPolicyErrorCodes.PolicyInUse);
		}
		if (model.Status == CollectionPolicyStatus.Active && entity.Status != CollectionPolicyStatus.Active)
		{
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add);
		}
		await EnsureUniqueAsync(input.AcademicYearId, input.PolicyName, input.PolicyCode, id);
		if (entity.IsDefault && (!model.IsDefault || model.Status != CollectionPolicyStatus.Active))
			throw new BusinessException(CollectionPolicyErrorCodes.DefaultPolicyCannotBeRemoved);
		if (model.Status == CollectionPolicyStatus.Active &&
			!await HasActiveDefaultAsync(input.AcademicYearId))
			model = model with { IsDefault = true };
		if (model.IsDefault)
			await ReplaceExistingDefaultAsync(input.AcademicYearId, id, input.PolicyName, input.ChangeReason);

		entity.Update(model);
		await repository.UpdateAsync(entity);
		await WriteVersionAsync(entity, "edited", input.ChangeReason);
		var dto = CollectionPolicyMapping.ToDto(entity);
		if (adoptVersion)
			await LazyServiceProvider.LazyGetRequiredService<FinancePolicyVersionUses>()
				.ApplyAsync("collection", id, entity.AcademicYearId, entity.Version,
					input.ExpectedDraftUseCount, input.UpdateExistingUses, input.ExpectedPublishedUseCount,
					input.ExistingUsesChangeReason ?? input.ChangeReason);
		return dto;
	}

	[Authorize]
	[UnitOfWork(isTransactional: true)]
	public async Task<CollectionPolicyDto> CloneAsync(Guid id, CollectionPolicyCloneRequestDto input)
	{
		await EnsureCanCloneAsync();

		var source = await GetRequiredReadAsync(id);
		var sourceDto = CollectionPolicyMapping.ToDto(source);
		var targetAcademicYearId = input.TargetAcademicYearId ?? source.AcademicYearId;
		var sameAcademicYear = targetAcademicYearId == source.AcademicYearId;

		var createDto = new CreateUpdateCollectionPolicyDto
		{
			AcademicYearId = targetAcademicYearId,
			PolicyName = string.IsNullOrWhiteSpace(input.Name)
				? FinanceName.NextCopy(source.PolicyName, await AsyncExecuter.ToListAsync(
					(await repository.GetQueryableAsync()).Where(x => x.AcademicYearId == targetAcademicYearId)
					.Select(x => x.PolicyName)))
				: FinanceName.Normalize(input.Name),
			// Sequential GUID prefixes can repeat. Use random GUID material within the code length limit.
			PolicyCode = $"CP-{Guid.NewGuid():N}"[..27].ToUpperInvariant(),
			Description = source.Description,
			Status = "Draft",
			IsDefault = false,
			EnableLateFee = sourceDto.EnableLateFee,
			GracePeriodDays = sourceDto.GracePeriodDays,
			LateFeeApplyOnFeeHeads = sameAcademicYear ? sourceDto.LateFeeApplyOnFeeHeads : new List<Guid>(),
			LateFeeType = sourceDto.LateFeeType,
			FlatAmount = sourceDto.FlatAmount,
			Percentage = sourceDto.Percentage,
			PercentageBase = sourceDto.PercentageBase,
			AmountPerDay = sourceDto.AmountPerDay,
			AmountPerWeek = sourceDto.AmountPerWeek,
			AmountPerMonth = sourceDto.AmountPerMonth,
			CompoundFrequency = sourceDto.CompoundFrequency,
			EscalationRules = sourceDto.EscalationRules,
			FeeHeadOverrides = sameAcademicYear ? sourceDto.FeeHeadOverrides : new List<CollectionPolicyFeeHeadOverrideDto>(),
			RoundingMethod = sourceDto.RoundingMethod,
			ConsiderAsIncome = sourceDto.ConsiderAsIncome,
			LateFeeIncomeHeadId = null,
			LateFeeIncomeCategoryId = sameAcademicYear ? sourceDto.LateFeeIncomeCategoryId : null,
			MaximumLateFeeAmount = sourceDto.MaximumLateFeeAmount,
			MaximumChargingDays = sourceDto.MaximumChargingDays,
			AllowOnlineCollection = sourceDto.AllowOnlineCollection,
			ReceiptGrouping = sourceDto.ReceiptGrouping,
			AllocationBasis = sourceDto.AllocationBasis
		};

		var model = await BuildValidatedModelAsync(createDto);
		await EnsureUniqueAsync(targetAcademicYearId, createDto.PolicyName, createDto.PolicyCode, null);
		var entity = new CollectionPolicy(GuidGenerator.Create(), CurrentTenant.Id, targetAcademicYearId, model);
		await repository.InsertAsync(entity);
		await WriteVersionAsync(entity, "cloned");
		return CollectionPolicyMapping.ToDto(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Delete)]
	public async Task ArchiveAsync(Guid id)
	{
		var entity = await GetEntityOrThrowAsync(id);
		if (entity.Status == CollectionPolicyStatus.Archived)
		{
			return;
		}
		if (entity.IsDefault)
			throw new BusinessException(CollectionPolicyErrorCodes.DefaultPolicyCannotBeRemoved);

		entity.Archive();
		await repository.UpdateAsync(entity);
		await WriteVersionAsync(entity, "archived");
	}

	[Authorize]
	public async Task<CollectionPolicyDto> UnarchiveAsync(Guid id)
	{
		await EnsureCanUnarchiveAsync();

		var entity = await GetEntityOrThrowAsync(id);
		if (entity.Status != CollectionPolicyStatus.Archived)
		{
			return CollectionPolicyMapping.ToDto(entity);
		}

		entity.Unarchive();
		await repository.UpdateAsync(entity);
		await WriteVersionAsync(entity, "unarchived");
		return CollectionPolicyMapping.ToDto(entity);
	}

	private async Task EnsureCanCloneAsync()
	{
		if (await AuthorizationService.IsGrantedAsync(
				ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add)
			|| await AuthorizationService.IsGrantedAsync(
				ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add))
		{
			return;
		}

		await AuthorizationService.CheckAsync(
			ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add);
	}

	private async Task EnsureCanUnarchiveAsync()
	{
		if (await AuthorizationService.IsGrantedAsync(
				ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add)
			|| await AuthorizationService.IsGrantedAsync(
				ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Delete))
		{
			return;
		}

		await AuthorizationService.CheckAsync(
			ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.Add);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.View)]
	public async Task<PagedResultDto<FinancePolicyVersionDto>> GetVersionsAsync(Guid id, FinancePolicyVersionListRequestDto input)
	{
		if (!await repository.AnyAsync(x => x.Id == id)) throw PolicyNotFound(id);

		var query = await versionRepository.GetQueryableAsync();
		query = query.Where(x => x.PolicyType == "collection" && x.PolicyId == id);
		if (input.VersionId is Guid versionId) query = query.Where(x => x.Id == versionId);

		var total = await AsyncExecuter.CountAsync(query);
		var items = await AsyncExecuter.ToListAsync(query
			.OrderByDescending(x => x.VersionNumber)
			.Skip(input.SkipCount)
			.Take(input.MaxResultCount <= 0 ? 50 : input.MaxResultCount)
			.Select(x => new FinancePolicyVersionDto
		{
			Id = x.Id,
			PolicyType = x.PolicyType,
			PolicyId = x.PolicyId,
			AcademicYearId = x.AcademicYearId,
			VersionNumber = x.VersionNumber,
			PolicyName = x.PolicyName,
			Status = x.Status,
			SnapshotJson = x.SnapshotJson,
			ChangeAction = x.ChangeAction,
			ChangeReason = x.ChangeReason,
			CreationTime = x.CreationTime,
			CreatorId = x.CreatorId
		}));

		await FinancePolicyVersionCreatorResolver.PopulateUserNamesAsync(items, UserRepository);
		return new PagedResultDto<FinancePolicyVersionDto>(total, items);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_CollectionPolicy.View)]
	public async Task<CollectionPolicySimulateResponseDto> SimulateAsync(Guid id, CollectionPolicySimulateRequestDto input)
	{
		var policy = await GetRequiredReadAsync(id);

		var isExempt = input.IsLateFeeExempt;
		var customGracePeriodDays = input.CustomGracePeriodDays;
		if (input.StudentId is { } studentId && input.FeeStructureId is { } feeStructureId)
		{
			var overrideQuery = await OverrideRepository.GetQueryableAsync();
			var overrideEntity = await AsyncExecuter.FirstOrDefaultAsync(overrideQuery
				.Where(o => o.StudentId == studentId && o.FeeStructureId == feeStructureId)
				.Select(o => new { o.IsLateFeeExempt, o.CustomGracePeriodDays }));
			isExempt = overrideEntity?.IsLateFeeExempt ?? isExempt;
			customGracePeriodDays = overrideEntity?.CustomGracePeriodDays ?? customGracePeriodDays;
		}

		var activeWindow = await ExceptionWindows.ResolveActiveWindowAsync(
			policy.AcademicYearId, input.FeeStructureId, PolicyClock.Now.Date);

		var lateFeeResult = LateFeeCalculation.Calculate(policy, new LateFeeCalculationInput(
			input.DaysLate,
			input.OutstandingAmount,
			input.OriginalFeeAmount ?? input.OutstandingAmount,
			input.RemainingBalance ?? input.OutstandingAmount,
			input.FeeHeadId,
			isExempt,
			customGracePeriodDays,
			activeWindow?.Effect,
			activeWindow?.ExtensionDays,
			activeWindow?.Label));

		var response = new CollectionPolicySimulateResponseDto
		{
			LateFee = lateFeeResult.LateFee,
			IsExempt = lateFeeResult.IsExempt,
			EffectiveDaysLate = lateFeeResult.EffectiveDaysLate,
			EffectiveGracePeriodDays = lateFeeResult.EffectiveGracePeriodDays,
			ExceptionWindowApplied = lateFeeResult.ExceptionWindowApplied,
			FeeHeadOverrideApplied = lateFeeResult.FeeHeadOverrideApplied,
			AmountBeforeCap = lateFeeResult.AmountBeforeCap,
			CappedBy = lateFeeResult.CappedBy,
			RoundingApplied = lateFeeResult.RoundingApplied,
			Explanation = lateFeeResult.Explanation
		};

		return response;
	}

	private async Task<CollectionPolicy> GetEntityOrThrowAsync(Guid id) =>
		await repository.FindAsync(id) ?? throw PolicyNotFound(id);

	private static BusinessException PolicyNotFound(Guid id) =>
		new BusinessException(CollectionPolicyErrorCodes.PolicyNotFound).WithData("id", id);

	private async Task<CollectionPolicy> GetRequiredReadAsync(Guid id)
	{
		using var tracking = repository.DisableTracking();
		return await GetEntityOrThrowAsync(id);
	}

	private async Task<List<CollectionPolicyDto>> ReadPoliciesAsync(IQueryable<CollectionPolicy> query)
	{
		var structures = await feeStructureRepository.GetQueryableAsync();
		var versions = (await versionRepository.GetQueryableAsync())
			.Where(x => x.PolicyType == "collection" && x.Status == "Active");
		var rows = await AsyncExecuter.ToListAsync(query.Select(x => new
		{
			Policy = x,
			IsUsed = structures.Any(s => s.CollectionPolicyId == x.Id),
			CurrentVersionId = x.Status == CollectionPolicyStatus.Active
				? versions.Where(v => v.PolicyId == x.Id && v.AcademicYearId == x.AcademicYearId && v.VersionNumber == x.Version)
					.Select(v => (Guid?)v.Id).FirstOrDefault()
				: null
		}));
		return rows.Select(row =>
		{
			var dto = CollectionPolicyMapping.ToDto(row.Policy);
			dto.IsUsedInDownstream = row.IsUsed;
			dto.CurrentVersionId = row.CurrentVersionId;
			return dto;
		}).ToList();
	}

	/// <summary>
	/// Transfers the academic-year default before the selected policy is saved. The unit of work
	/// keeps demotion and promotion atomic, while the filtered unique index remains the final guard.
	/// </summary>
	private async Task ReplaceExistingDefaultAsync(
		Guid academicYearId, Guid? excludeId, string replacementName, string? reason)
	{
		var existingDefaults = await repository.GetListAsync(x =>
			x.AcademicYearId == academicYearId &&
			x.IsDefault &&
			(excludeId == null || x.Id != excludeId));

		foreach (var existingDefault in existingDefaults)
		{
			existingDefault.SetDefault(false);
			await repository.UpdateAsync(existingDefault);
			await WriteVersionAsync(
				existingDefault,
				"default_replaced",
				reason ?? $"Default replaced by {replacementName}.");
		}
	}

	private async Task<bool> HasActiveDefaultAsync(Guid academicYearId) =>
		await repository.AnyAsync(x => x.AcademicYearId == academicYearId &&
			x.Status == CollectionPolicyStatus.Active && x.IsDefault);

	private async Task EnsureUniqueAsync(Guid academicYearId, string name, string code, Guid? excludeId)
	{
		var normalizedName = FinanceName.Normalize(name);
		var normalizedCode = code.Trim().ToUpperInvariant();
		var query = await repository.GetQueryableAsync();
		var candidates = await AsyncExecuter.ToListAsync(query.Where(x => x.AcademicYearId == academicYearId &&
			(!excludeId.HasValue || x.Id != excludeId.Value))
			.Select(x => new { x.PolicyName, x.Status, DuplicateCode = x.PolicyCode.ToUpper() == normalizedCode }));
		var existing = candidates.FirstOrDefault(x => FinanceName.Equals(x.PolicyName, normalizedName));
		if (existing != null)
			throw new BusinessException(CollectionPolicyErrorCodes.DuplicateName)
				.WithData("Name", normalizedName)
				.WithData("Location", existing.Status == CollectionPolicyStatus.Archived ? "Archived" : "Current");
		if (candidates.Any(x => x.DuplicateCode))
			throw new BusinessException(CollectionPolicyErrorCodes.DuplicatePolicyCode).WithData("Code", normalizedCode);
	}

	private async Task<CollectionPolicyUpdateModel> BuildValidatedModelAsync(CreateUpdateCollectionPolicyDto input)
	{
		await ScopeAccess.EnsureAcademicContextAccessibleAsync(input.AcademicYearId, null, null, null, null);
		if (input.LateFeeIncomeCategoryId.HasValue || (input.EnableLateFee && input.Status == "Active"))
		{
			await ReferenceLock.AcquireAsync();
			await Routing.RequireCategoryAsync(input.AcademicYearId, input.LateFeeIncomeCategoryId, TransactionType.Income);
		}
		var year = await AcademicYearRepository.FindAsync(input.AcademicYearId)
			?? throw new BusinessException(CollectionPolicyErrorCodes.AcademicYearRequired);
		var model = CollectionPolicyMapping.ToUpdateModel(input, year.StartDate.Date, year.EndDate.Date).NormalizeForWrite();
		var feeHeadIds = model.LateFeeApplyOnFeeHeads
			.Concat(model.FeeHeadOverrides.Select(x => x.FeeHeadId))
			.Distinct().ToList();
		if (feeHeadIds.Count > 0)
		{
			var heads = await FeeHeadRepository.GetListAsync(x => feeHeadIds.Contains(x.Id));
			if (heads.Count != feeHeadIds.Count || heads.Any(x => x.AcademicYearId != input.AcademicYearId || !x.IsActive))
			{
				throw new BusinessException(CollectionPolicyErrorCodes.InvalidFeeHeadReference);
			}

			var categoryIds = heads.Select(x => x.FeeCategoryId).Distinct().ToList();
			var activeCategoryCount = await FeeCategoryRepository.CountAsync(x =>
				categoryIds.Contains(x.Id) &&
				x.AcademicYearId == input.AcademicYearId &&
				x.IsActive);
			if (activeCategoryCount != categoryIds.Count)
			{
				throw new BusinessException(CollectionPolicyErrorCodes.InvalidFeeHeadReference)
					.WithData("reason", "inactive_fee_category");
			}
		}

		return model;
	}

	private async Task WriteVersionAsync(
		CollectionPolicy entity,
		string changeAction,
		string? changeReason = null)
	{
		var version = new FinancePolicyVersion(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			"collection",
			entity.Id,
			entity.AcademicYearId,
			entity.Version,
			entity.PolicyName,
			CollectionPolicyMapping.MapStatus(entity.Status),
			entity.ToSnapshot().Serialize(),
			changeAction,
			changeReason);

		await LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(entity.AcademicYearId,
			FinanceAuditEntityTypes.CollectionPolicy, entity.Id, "Collection policy", FinanceAuditActions.Update, $"Policy {changeAction}.");
		// Save the policy, snapshot and audit together. Default demotion is still saved
		// before the replacement default is inserted or promoted.
		await versionRepository.InsertAsync(version, autoSave: true);
	}
}
