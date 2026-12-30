using ShikshaMitra.Finance;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using System;
using ShikshaMitra.Finance.Audit;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

namespace ShikshaMitra.Domain.Finance.Policies;

[RemoteService(false)]
[Authorize]
public class RefundPolicyAppService(
	IRepository<RefundPolicy, Guid> repository,
	IRepository<FinancePolicyVersion, Guid> versionRepository,
	IRepository<FeeStructure, Guid> feeStructureRepository,
	IRepository<StudentFeeStructure, Guid> studentFeeStructureRepository)
	: ApplicationService, IRefundPolicyAppService
{
	private IRepository<FeeHead, Guid> FeeHeads => LazyServiceProvider.LazyGetRequiredService<IRepository<FeeHead, Guid>>();
	private IRepository<TransactionCategory, Guid> ExpenseCategories => LazyServiceProvider.LazyGetRequiredService<IRepository<TransactionCategory, Guid>>();
	private IRepository<BankAccount, Guid> BankAccounts => LazyServiceProvider.LazyGetRequiredService<IRepository<BankAccount, Guid>>();
	private IRepository<AcademicYear, Guid> AcademicYears => LazyServiceProvider.LazyGetRequiredService<IRepository<AcademicYear, Guid>>();
	private IRepository<IdentityUser, Guid> Users => LazyServiceProvider.LazyGetRequiredService<IRepository<IdentityUser, Guid>>();
	private FinanceRoutingManager Routing => LazyServiceProvider.LazyGetRequiredService<FinanceRoutingManager>();
	private FinanceScopeAccessService ScopeAccess => LazyServiceProvider.LazyGetRequiredService<FinanceScopeAccessService>();
	private RefundPolicyCalculationService Calculation => LazyServiceProvider.LazyGetRequiredService<RefundPolicyCalculationService>();
	private ITransactionCategoryReferenceLock ReferenceLock => LazyServiceProvider.LazyGetRequiredService<ITransactionCategoryReferenceLock>();

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.View)]
	public async Task<PagedResultDto<RefundPolicyDto>> GetListAsync(RefundPolicyListRequestDto input)
	{
		using var tracking = repository.DisableTracking();
		var query = FilterList(await repository.GetQueryableAsync(), input);
		var structures = await feeStructureRepository.GetQueryableAsync();
		var assignments = await studentFeeStructureRepository.GetQueryableAsync();
		var versions = await versionRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(ListPage(query, structures, assignments, versions, input));
		var total = rows.Count > 0 ? rows[0].TotalCount : input.SkipCount > 0 ? await AsyncExecuter.CountAsync(query) : 0;
		var items = rows.Select(row =>
		{
			var item = RefundPolicyMapping.ToDto(row.Policy);
			item.IsUsedInDownstream = row.IsUsed;
			item.CurrentVersionId = row.CurrentVersionId;
			return item;
		}).ToList();
		return new PagedResultDto<RefundPolicyDto>(total, items);
	}

	private static IQueryable<RefundPolicy> FilterList(IQueryable<RefundPolicy> query, RefundPolicyListRequestDto input)
	{
		query = query.Where(x => x.AcademicYearId == input.AcademicYearId);
		if (!string.IsNullOrWhiteSpace(input.Status))
		{
			var status = ParseListStatus(input.Status);
			query = query.Where(x => x.Status == status);
		}
		else if (!input.IncludeArchived)
		{
			query = query.Where(x => x.Status != RefundPolicyStatus.Archived);
		}
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLower();
			query = query.Where(x => x.PolicyName.ToLower().Contains(search) || x.PolicyCode.ToLower().Contains(search));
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
		if (Enum.TryParse<RefundAmountMode>(input.AmountMode, true, out var amountMode) && Enum.IsDefined(amountMode))
			query = query.Where(x => x.AmountMode == amountMode);
		if (Enum.TryParse<RefundFeeHeadScope>(input.FeeHeadScope, true, out var feeHeadScope) && Enum.IsDefined(feeHeadScope))
			query = query.Where(x => x.FeeHeadScope == feeHeadScope);
		if (Enum.TryParse<RefundPayoutMethod>(input.AllowedPayoutMethod, true, out var payoutMethod) && Enum.IsDefined(payoutMethod))
		{
			// RefundPolicy persists payout enums as JSON numbers.
			var method = ((int)payoutMethod).ToString();
			var only = $"[{method}]";
			var first = $"[{method},";
			var middle = $",{method},";
			var last = $",{method}]";
			query = query.Where(x => x.AllowedPayoutMethodsJson == only ||
				x.AllowedPayoutMethodsJson.StartsWith(first) ||
				x.AllowedPayoutMethodsJson.Contains(middle) ||
				x.AllowedPayoutMethodsJson.EndsWith(last));
		}
		if (input.AllowPartialRefund.HasValue)
			query = query.Where(x => x.AllowPartialRefund == input.AllowPartialRefund.Value);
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

		return query;
	}

	private sealed record ListRow(RefundPolicy Policy, int TotalCount, bool IsUsed, Guid? CurrentVersionId);

	private static IQueryable<ListRow> ListPage(IQueryable<RefundPolicy> query, IQueryable<FeeStructure> structures,
		IQueryable<StudentFeeStructure> assignments, IQueryable<FinancePolicyVersion> versions, RefundPolicyListRequestDto input)
	{
		// These arrays contain only GUIDs or numeric enums, never nested values or
		// strings containing commas. Counting separators translates on both providers
		// and keeps JSON-backed sorts in SQL without hydrating the entire catalogue.
		var candidates = query.Select(policy => new
		{
			Policy = policy,
			FeeHeadCount = policy.ApplicableFeeHeadIdsJson.Replace(" ", "").Replace("\r", "").Replace("\n", "").Replace("\t", "") == "[]"
				? 0 : policy.ApplicableFeeHeadIdsJson.Length - policy.ApplicableFeeHeadIdsJson.Replace(",", "").Length + 1,
			PayoutCount = policy.AllowedPayoutMethodsJson.Replace(" ", "").Replace("\r", "").Replace("\n", "").Replace("\t", "") == "[]"
				? 0 : policy.AllowedPayoutMethodsJson.Length - policy.AllowedPayoutMethodsJson.Replace(",", "").Length + 1
		});
		var sortParts = input.Sorting?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
		var sortColumn = sortParts.Length > 0 ? sortParts[0].ToLowerInvariant() : string.Empty;
		var descending = sortParts.Length > 1 && sortParts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
		var sorted = sortColumn switch
		{
			"policyname" => descending ? candidates.OrderByDescending(x => x.Policy.PolicyName) : candidates.OrderBy(x => x.Policy.PolicyName),
			"amountmode" => descending
				? candidates.OrderByDescending(x => x.Policy.AmountMode == RefundAmountMode.FixedAmount ? 0 :
					x.Policy.AmountMode == RefundAmountMode.RemainingPaidAmount ? 1 : x.Policy.AmountMode == RefundAmountMode.Percentage ? 2 : 3)
				: candidates.OrderBy(x => x.Policy.AmountMode == RefundAmountMode.FixedAmount ? 0 :
					x.Policy.AmountMode == RefundAmountMode.RemainingPaidAmount ? 1 : x.Policy.AmountMode == RefundAmountMode.Percentage ? 2 : 3),
			"feeheadscope" => descending
				? candidates.OrderByDescending(x => x.Policy.FeeHeadScope).ThenByDescending(x => x.FeeHeadCount)
				: candidates.OrderBy(x => x.Policy.FeeHeadScope).ThenBy(x => x.FeeHeadCount),
			"allowedpayoutmethods" => descending
				? candidates.OrderByDescending(x => x.PayoutCount)
				: candidates.OrderBy(x => x.PayoutCount),
			"allowpartialrefund" => descending ? candidates.OrderBy(x => x.Policy.AllowPartialRefund) : candidates.OrderByDescending(x => x.Policy.AllowPartialRefund),
			"updatedat" => descending ? candidates.OrderByDescending(x => x.Policy.LastModificationTime ?? x.Policy.CreationTime) : candidates.OrderBy(x => x.Policy.LastModificationTime ?? x.Policy.CreationTime),
			"status" => descending
				? candidates.OrderByDescending(x => x.Policy.Status == RefundPolicyStatus.Active ? 0 : x.Policy.Status == RefundPolicyStatus.Archived ? 1 : 2)
				: candidates.OrderBy(x => x.Policy.Status == RefundPolicyStatus.Active ? 0 : x.Policy.Status == RefundPolicyStatus.Archived ? 1 : 2),
			_ => candidates.OrderByDescending(x => x.Policy.IsDefault)
				.ThenByDescending(x => x.Policy.Status == RefundPolicyStatus.Active)
				.ThenByDescending(x => x.Policy.CreationTime)
		};
		return sorted.ThenBy(x => x.Policy.Id)
			.Skip(input.SkipCount)
			.Take(input.MaxResultCount <= 0 ? 50 : input.MaxResultCount)
			.Select(x => new ListRow(x.Policy, query.Count(),
				structures.Any(s => s.RefundPolicyId == x.Policy.Id) || assignments.Any(s => s.RefundPolicyId == x.Policy.Id),
				x.Policy.Status == RefundPolicyStatus.Active ? versions.Where(v => v.PolicyType == "refund" && v.Status == "Active" &&
					v.PolicyId == x.Policy.Id && v.AcademicYearId == x.Policy.AcademicYearId && v.VersionNumber == x.Policy.Version)
					.Select(v => (Guid?)v.Id).FirstOrDefault() : null));
	}

	// Translation only. The async enumerator is disposed without executing the query.
	public static async Task PrepareListPlansAsync(IQueryable<RefundPolicy> policies, IQueryable<FeeStructure> structures,
		IQueryable<StudentFeeStructure> assignments, IQueryable<FinancePolicyVersion> versions, CancellationToken token)
	{
		foreach (var includeArchived in new[] { true, false })
		{
			var input = new RefundPolicyListRequestDto { AcademicYearId = Guid.Empty, IncludeArchived = includeArchived, MaxResultCount = 10 };
			await FeeSettingsQueryPreparation.PrepareAsync(ListPage(FilterList(policies, input), structures, assignments, versions, input), token);
		}
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.View)]
	public async Task<RefundPolicyDto> GetAsync(Guid id)
	{
		using var tracking = repository.DisableTracking();
		var entity = await GetRequiredAsync(id);
		var dto = RefundPolicyMapping.ToDto(entity);
		await PopulateDisplayNamesAsync(dto);
		dto.IsUsedInDownstream = (await GetUsedIdsAsync([id])).Contains(id);
		return dto;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.View)]
	public async Task<RefundPolicyImpactDto> GetImpactAsync(Guid id)
	{
		var policies = await repository.GetQueryableAsync();
		var structures = await feeStructureRepository.GetQueryableAsync();
		var assignments = await studentFeeStructureRepository.GetQueryableAsync();
		var row = await AsyncExecuter.FirstOrDefaultAsync(policies.Where(x => x.Id == id).Select(x => new
		{
			x.Id, x.PolicyName, x.Status, x.Version,
			Structures = structures.Count(s => s.RefundPolicyId == x.Id),
			Assignments = assignments.Count(s => s.RefundPolicyId == x.Id)
		})) ?? throw new BusinessException(RefundPolicyErrorCodes.PolicyNotFound).WithData("id", id);
		return new RefundPolicyImpactDto
		{
			PolicyId = row.Id,
			PolicyName = row.PolicyName,
			Status = row.Status.ToString(),
			CurrentVersion = row.Version,
			AttachedFeeStructureCount = row.Structures,
			StudentAssignmentCount = row.Assignments,
			ChangeReasonRequired = row.Status == RefundPolicyStatus.Active
		};
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.Add)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.ReadCommitted)]
	public async Task<RefundPolicyDto> CreateAsync(CreateUpdateRefundPolicyDto input)
	{
		await EnsureAcademicYearAccessibleAsync(input.AcademicYearId);
		await ReferenceLock.AcquireAsync();
		var references = await EnsureReferencesAsync(input);
		return await SaveNewAsync(input, "created", references);
	}

	private async Task<RefundPolicyDto> SaveNewAsync(CreateUpdateRefundPolicyDto input, string action, ReferenceNames references)
	{
		var code = string.IsNullOrWhiteSpace(input.PolicyCode)
			? $"REF-{Guid.NewGuid():N}"[..28].ToUpperInvariant()
			: input.PolicyCode.Trim().ToUpperInvariant();
		await EnsureUniqueAsync(input.AcademicYearId, input.PolicyName, code, null);
		var model = RefundPolicyMapping.ToUpdateModel(input, code);
		if (model.Status == RefundPolicyStatus.Active &&
			!await HasActiveDefaultAsync(input.AcademicYearId))
			model = model with { IsDefault = true };
		if (model.IsDefault)
			await ReplaceExistingDefaultAsync(input.AcademicYearId, null, input.PolicyName, input.ChangeReason);
		var entity = new RefundPolicy(
			GuidGenerator.Create(), CurrentTenant.Id, input.AcademicYearId,
			model);
		await repository.InsertAsync(entity, autoSave: true);
		await WriteVersionAsync(entity, action, references: references);
		return RefundPolicyMapping.ToDto(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.Add)]
	public async Task<FinancePolicyVersionImpactDto> GetVersionImpactAsync(Guid id)
	{
		using var tracking = repository.DisableTracking();
		var entity = await GetRequiredAsync(id);
		return await LazyServiceProvider.LazyGetRequiredService<FinancePolicyVersionUses>()
			.PreviewAsync("refund", id, entity.AcademicYearId, entity.Version);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.Add)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.ReadCommitted)]
	public async Task<RefundPolicyDto> UpdateAsync(Guid id, CreateUpdateRefundPolicyDto input)
	{
		var entity = await GetRequiredAsync(id);
		var adoptVersion = input.UpdateDraftUses || input.UpdateExistingUses;
		FinancePolicyVersionUses.CheckExpectedVersion(input.ExpectedPolicyVersion, entity.Version, adoptVersion,
			RefundPolicyErrorCodes.ConcurrencyConflict);
		EnsureConcurrency(entity, input.ConcurrencyStamp);
		if (entity.Status == RefundPolicyStatus.Archived)
			throw new BusinessException(RefundPolicyErrorCodes.ArchivedPolicyNotEditable);
		if (entity.AcademicYearId != input.AcademicYearId)
			throw new BusinessException(RefundPolicyErrorCodes.AcademicYearCannotChange);
		var targetStatus = RefundPolicyMapping.ParseStatus(input.Status);
		if (entity.Status == RefundPolicyStatus.Active && targetStatus == RefundPolicyStatus.Draft &&
			(await GetUsedIdsAsync([id])).Contains(id))
			throw new BusinessException(RefundPolicyErrorCodes.PolicyInUse);
		if (entity.Status == RefundPolicyStatus.Active && string.IsNullOrWhiteSpace(input.ChangeReason))
			throw new BusinessException(RefundPolicyErrorCodes.ChangeReasonRequired);

		await EnsureAcademicYearAccessibleAsync(input.AcademicYearId);
		await ReferenceLock.AcquireAsync();
		var references = await EnsureReferencesAsync(input);
		var code = string.IsNullOrWhiteSpace(input.PolicyCode) ? entity.PolicyCode : input.PolicyCode.Trim().ToUpperInvariant();
		await EnsureUniqueAsync(input.AcademicYearId, input.PolicyName, code, id);
		if (entity.IsDefault && (!input.IsDefault || targetStatus != RefundPolicyStatus.Active))
			throw new BusinessException(RefundPolicyErrorCodes.DefaultPolicyCannotBeRemoved);
		var model = RefundPolicyMapping.ToUpdateModel(input, code);
		if (model.Status == RefundPolicyStatus.Active &&
			!await HasActiveDefaultAsync(input.AcademicYearId))
			model = model with { IsDefault = true };
		if (model.IsDefault)
			await ReplaceExistingDefaultAsync(input.AcademicYearId, id, input.PolicyName, input.ChangeReason);
		entity.Update(model);
		await repository.UpdateAsync(entity, autoSave: true);
		await WriteVersionAsync(entity, "edited", input.ChangeReason, references);
		if (adoptVersion)
			await LazyServiceProvider.LazyGetRequiredService<FinancePolicyVersionUses>()
				.ApplyAsync("refund", id, entity.AcademicYearId, entity.Version,
					input.ExpectedDraftUseCount, input.UpdateExistingUses, input.ExpectedPublishedUseCount,
					input.ExistingUsesChangeReason ?? input.ChangeReason);
		return RefundPolicyMapping.ToDto(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.Add)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.ReadCommitted)]
	public async Task<RefundPolicyDto> CloneAsync(Guid id, RefundPolicyCloneRequestDto input)
	{
		var source = await GetRequiredAsync(id);
		var targetYear = input.TargetAcademicYearId ?? source.AcademicYearId;
		var sameYear = targetYear == source.AcademicYearId;
		await EnsureAcademicYearAccessibleAsync(source.AcademicYearId);
		if (!sameYear)
		{
			await EnsureAcademicYearAccessibleAsync(targetYear);
			if (source.FeeHeadScope == RefundFeeHeadScope.SelectedFeeHeads)
				throw new BusinessException(RefundPolicyErrorCodes.CloneRequiresTargetFeeHeads);
		}

		var requestedName = FinanceName.Normalize(input.Name);
		if (requestedName.Length is 1 or 2 or > 128)
			throw new BusinessException(RefundPolicyErrorCodes.InvalidCloneName);

		await ReferenceLock.AcquireAsync();
		var copy = new CreateUpdateRefundPolicyDto
		{
			AcademicYearId = targetYear,
			PolicyName = requestedName.Length == 0
				? FinanceName.NextCopy(source.PolicyName, await AsyncExecuter.ToListAsync(
					(await repository.GetQueryableAsync()).Where(x => x.AcademicYearId == targetYear)
					.Select(x => x.PolicyName)))
				: requestedName,
			Status = "Draft",
			IsDefault = false,
			Description = source.Description,
			FeeHeadScope = source.FeeHeadScope.ToString(),
			ApplicableFeeHeadIds = [.. source.GetApplicableFeeHeadIds()],
			IncludePaidCharges = source.IncludePaidCharges,
			IncludePaidLateFee = source.IncludePaidLateFee,
			AllowPartialRefund = source.AllowPartialRefund,
			AmountMode = source.AmountMode.ToString(),
			PercentageValue = source.PercentageValue,
			FixedAmount = source.FixedAmount,
			MaximumPerRequest = source.MaximumPerRequest,
			MaximumPerStudentYear = source.MaximumPerStudentYear,
			RoundingMethod = source.RoundingMethod.ToString(),
			DeductionType = source.DeductionType.ToString(),
			DeductionValue = source.DeductionValue,
			MaximumDeduction = source.MaximumDeduction,
			DeductionExplanation = source.DeductionExplanation,
			AllowedPayoutMethods = source.GetAllowedPayoutMethods().Select(x => x.ToString()).ToList(),
			ExpenseCategoryId = sameYear ? source.ExpenseCategoryId : null,
			DefaultPayingBankAccountId = sameYear ? source.DefaultPayingBankAccountId : null,
			ProcessingTargetDays = source.ProcessingTargetDays
		};
		var references = await EnsureReferencesAsync(copy);
		return await SaveNewAsync(copy, "cloned", references);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.Delete)]
	public async Task ArchiveAsync(Guid id)
	{
		var entity = await GetRequiredAsync(id);
		if (entity.Status == RefundPolicyStatus.Archived) return;
		if (entity.IsDefault)
			throw new BusinessException(RefundPolicyErrorCodes.DefaultPolicyCannotBeRemoved);
		entity.Archive();
		await repository.UpdateAsync(entity, autoSave: true);
		await WriteVersionAsync(entity, "archived");
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.Add)]
	public async Task<RefundPolicyDto> UnarchiveAsync(Guid id)
	{
		var entity = await GetRequiredAsync(id);
		if (entity.Status != RefundPolicyStatus.Archived) return RefundPolicyMapping.ToDto(entity);
		entity.Unarchive();
		await repository.UpdateAsync(entity, autoSave: true);
		await WriteVersionAsync(entity, "unarchived");
		return RefundPolicyMapping.ToDto(entity);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.View)]
	public async Task<PagedResultDto<FinancePolicyVersionDto>> GetVersionsAsync(
		Guid id, FinancePolicyVersionListRequestDto input)
	{
		using var tracking = repository.DisableTracking();
		await GetRequiredAsync(id);
		var query = (await versionRepository.GetQueryableAsync())
			.Where(x => x.PolicyType == "refund" && x.PolicyId == id);
		if (input.VersionId is Guid versionId) query = query.Where(x => x.Id == versionId);
		var total = await AsyncExecuter.CountAsync(query);
		var items = await AsyncExecuter.ToListAsync(query.OrderByDescending(x => x.VersionNumber)
			.Skip(input.SkipCount).Take(input.MaxResultCount <= 0 ? 50 : input.MaxResultCount)
			.Select(x => new FinancePolicyVersionDto
		{
			Id = x.Id, PolicyType = x.PolicyType, PolicyId = x.PolicyId,
			AcademicYearId = x.AcademicYearId, VersionNumber = x.VersionNumber,
			PolicyName = x.PolicyName, Status = x.Status, SnapshotJson = x.SnapshotJson,
			ChangeAction = x.ChangeAction, ChangeReason = x.ChangeReason,
			CreationTime = x.CreationTime, CreatorId = x.CreatorId
		}));
		await FinancePolicyVersionCreatorResolver.PopulateUserNamesAsync(items, Users);
		return new PagedResultDto<FinancePolicyVersionDto>(total, items);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Policies_RefundPolicy.View)]
	public async Task<RefundPolicySimulateResponseDto> SimulateAsync(Guid id, RefundPolicySimulateRequestDto input)
	{
		using var tracking = repository.DisableTracking();
		var entity = await GetRequiredAsync(id);
		var result = Calculation.Calculate(entity.ToSnapshot(), new RefundPolicyCalculationInput(
			input.SettledPaidAmount,
			input.PriorProcessedRefund,
			input.ActiveReservation,
			input.StudentYearRefundedOrReserved,
			input.RequestedAmount));
		return new RefundPolicySimulateResponseDto
		{
			SettledPaidAmount = result.SettledPaidAmount,
			PriorProcessedRefund = result.PriorProcessedRefund,
			ActiveReservation = result.ActiveReservation,
			RemainingEligible = result.RemainingEligible,
			RawRefund = result.RawRefund,
			DeductionAmount = result.DeductionAmount,
			CapAdjustment = result.CapAdjustment,
			FinalRefund = result.FinalRefund,
			Explanation = $"{entity.AmountMode}; {entity.DeductionType} deduction; {entity.RoundingMethod} rounding."
		};
	}

	private async Task EnsureAcademicYearAccessibleAsync(Guid academicYearId)
	{
		if (academicYearId == Guid.Empty || await AcademicYears.FindAsync(academicYearId) == null)
			throw new BusinessException(RefundPolicyErrorCodes.AcademicYearRequired);
		await ScopeAccess.EnsureAcademicContextAccessibleAsync(academicYearId, null, null, null, null);
	}

	private async Task<ReferenceNames> EnsureReferencesAsync(CreateUpdateRefundPolicyDto input)
	{
		var active = RefundPolicyMapping.ParseStatus(input.Status) == RefundPolicyStatus.Active;
		var category = active || input.ExpenseCategoryId.HasValue
			? await Routing.RequireCategoryAsync(input.AcademicYearId, input.ExpenseCategoryId, TransactionType.Expense) : null;
		var bank = input.DefaultPayingBankAccountId.HasValue || (active && input.AllowedPayoutMethods.Any(x => x != "Cash"))
			? await Routing.RequireBankAsync(input.AcademicYearId, input.DefaultPayingBankAccountId) : null;
		var names = new Dictionary<Guid, string>();
		if (!string.Equals(input.FeeHeadScope, RefundFeeHeadScope.SelectedFeeHeads.ToString(), StringComparison.OrdinalIgnoreCase))
			return new(names, category?.Name, bank == null ? null : MaskBankName(bank.BankName, bank.AccountNumber));
		var ids = input.ApplicableFeeHeadIds.Distinct().ToArray();
		var heads = await AsyncExecuter.ToListAsync((await FeeHeads.GetQueryableAsync())
			.Where(x => Enumerable.Contains(ids, x.Id) && x.IsActive && x.AcademicYearId == input.AcademicYearId)
			.Select(x => new { x.Id, x.Name }));
		if (ids.Length == 0 || heads.Count != ids.Length)
			throw new BusinessException(RefundPolicyErrorCodes.InvalidFeeHeadReference);
		return new(heads.ToDictionary(x => x.Id, x => x.Name), category?.Name,
			bank == null ? null : MaskBankName(bank.BankName, bank.AccountNumber));
	}

	private async Task<RefundPolicy> GetRequiredAsync(Guid id) =>
		await repository.FindAsync(id) ??
		throw new BusinessException(RefundPolicyErrorCodes.PolicyNotFound).WithData("id", id);

	private async Task EnsureUniqueAsync(Guid yearId, string name, string code, Guid? excludeId)
	{
		var normalizedName = FinanceName.Normalize(name);
		var normalizedCode = code.Trim().ToUpperInvariant();
		var query = await repository.GetQueryableAsync();
		var candidates = await AsyncExecuter.ToListAsync(query.Where(x => x.AcademicYearId == yearId &&
			(!excludeId.HasValue || x.Id != excludeId.Value)).Select(x => new { x.PolicyName, x.Status }));
		var existing = candidates.FirstOrDefault(x => FinanceName.Equals(x.PolicyName, normalizedName));
		if (existing != null)
			throw new BusinessException(RefundPolicyErrorCodes.DuplicateName)
				.WithData("Name", normalizedName)
				.WithData("Location", existing.Status == RefundPolicyStatus.Archived ? "Archived" : "Current");
		if (await AsyncExecuter.AnyAsync(query.Where(x => x.AcademicYearId == yearId &&
			x.PolicyCode.ToUpper() == normalizedCode && (!excludeId.HasValue || x.Id != excludeId.Value))))
			throw new BusinessException(RefundPolicyErrorCodes.DuplicateCode).WithData("Code", normalizedCode);
	}

	private async Task<HashSet<Guid>> GetUsedIdsAsync(List<Guid> ids)
	{
		if (ids.Count == 0) return [];
		var feeStructureQuery = await feeStructureRepository.GetQueryableAsync();
		var assignmentQuery = await studentFeeStructureRepository.GetQueryableAsync();
		var feeStructurePolicyIds = feeStructureQuery
			.Where(x => x.RefundPolicyId.HasValue && Enumerable.Contains(ids, x.RefundPolicyId.Value))
			.Select(x => x.RefundPolicyId!.Value);
		var assignmentPolicyIds = assignmentQuery
			.Where(x => x.RefundPolicyId.HasValue && Enumerable.Contains(ids, x.RefundPolicyId.Value))
			.Select(x => x.RefundPolicyId!.Value);
		return (await AsyncExecuter.ToListAsync(feeStructurePolicyIds.Union(assignmentPolicyIds))).ToHashSet();
	}

	private async Task ReplaceExistingDefaultAsync(
		Guid academicYearId, Guid? excludeId, string replacementName, string? reason)
	{
		var existingDefaults = await repository.GetListAsync(x =>
			x.AcademicYearId == academicYearId && x.IsDefault &&
			(!excludeId.HasValue || x.Id != excludeId.Value));
		foreach (var existingDefault in existingDefaults)
		{
			existingDefault.SetDefault(false);
			await repository.UpdateAsync(existingDefault, autoSave: true);
			await WriteVersionAsync(
				existingDefault,
				"default_replaced",
				reason ?? $"Default replaced by {replacementName}.");
		}
	}

	private async Task<bool> HasActiveDefaultAsync(Guid academicYearId) =>
		await repository.AnyAsync(x => x.AcademicYearId == academicYearId &&
			x.Status == RefundPolicyStatus.Active && x.IsDefault);

	private sealed record ReferenceNames(Dictionary<Guid, string> FeeHeadNames, string? ExpenseCategoryName,
		string? DefaultPayingBankAccountName);

	private sealed record VersionEvidence(Guid Id, Guid AcademicYearId, int VersionNumber, string Status, string SnapshotJson);

	private Task<VersionEvidence?> GetLatestVersionAsync(Guid policyId, IQueryable<FinancePolicyVersion> versions) =>
		AsyncExecuter.FirstOrDefaultAsync(versions.Where(x => x.PolicyType == "refund" && x.PolicyId == policyId)
			.OrderByDescending(x => x.VersionNumber)
			.Select(x => new VersionEvidence(x.Id, x.AcademicYearId, x.VersionNumber, x.Status, x.SnapshotJson)));

	private static RefundPolicySnapshot? ReadSnapshot(VersionEvidence? version)
	{
		if (version == null) return null;
		try { return JsonSerializer.Deserialize<RefundPolicySnapshot>(version.SnapshotJson); }
		catch (JsonException) { return null; } // Preserve legacy snapshot handling.
	}

	private async Task WriteVersionAsync(RefundPolicy entity, string action, string? reason = null, ReferenceNames? references = null)
	{
		await LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(entity.AcademicYearId,
			FinanceAuditEntityTypes.RefundPolicy, entity.Id, "Refund policy", FinanceAuditActions.Update, $"Policy {action}.");
		var snapshot = entity.ToSnapshot();
		var ids = snapshot.ApplicableFeeHeadIds.Distinct().ToList();
		if (references == null)
		{
			var heads = ids.Count == 0 ? [] : await ReadFeeHeadNamesAsync(ids);
			references = new(heads.ToDictionary(x => x.Id, x => x.Name),
				await ReadExpenseNameAsync(entity.ExpenseCategoryId), await ReadBankNameAsync(entity.DefaultPayingBankAccountId));
		}
		var names = references.FeeHeadNames;
		// New policies have no history. Existing rows need only the most recent
		// snapshot when a historical display-name fallback could be used.
		var previous = entity.Version > 1 && (ids.Any(id => !names.ContainsKey(id)) ||
			references.ExpenseCategoryName == null || references.DefaultPayingBankAccountName == null)
			? ReadSnapshot(await GetLatestVersionAsync(entity.Id, await versionRepository.GetQueryableAsync())) : null;
		foreach (var id in ids)
			if (!names.ContainsKey(id) && previous?.FeeHeadNames?.TryGetValue(id, out var oldName) == true)
				names[id] = oldName;
		snapshot = snapshot with {
			FeeHeadNames = names,
			ExpenseCategoryName = references.ExpenseCategoryName ?? (entity.ExpenseCategoryId == previous?.ExpenseCategoryId ? previous?.ExpenseCategoryName : null),
			DefaultPayingBankAccountName = references.DefaultPayingBankAccountName ??
				(entity.DefaultPayingBankAccountId == previous?.DefaultPayingBankAccountId ? previous?.DefaultPayingBankAccountName : null)
		};
		await versionRepository.InsertAsync(new FinancePolicyVersion(
			GuidGenerator.Create(), CurrentTenant.Id, "refund", entity.Id,
			entity.AcademicYearId, entity.Version, entity.PolicyName, entity.Status.ToString(),
			JsonSerializer.Serialize(snapshot), action, reason), autoSave: true);
	}

	private async Task PopulateDisplayNamesAsync(RefundPolicyDto dto)
	{
		var ids = dto.ApplicableFeeHeadIds.Distinct().ToList();
		var heads = ids.Count == 0 ? [] : await ReadFeeHeadNamesAsync(ids);
		foreach (var head in heads)
		{
			dto.FeeHeadNames[head.Id] = head.Name;
			dto.FeeHeadStatuses[head.Id] = head.IsActive ? "Active" : "Inactive";
		}
		var latest = await GetLatestVersionAsync(dto.Id, await versionRepository.GetQueryableAsync());
		var recorded = ReadSnapshot(latest);
		foreach (var id in ids.Where(id => !dto.FeeHeadNames.ContainsKey(id)))
		{
			if (recorded?.FeeHeadNames?.TryGetValue(id, out var name) == true)
			{
				dto.FeeHeadNames[id] = name;
				dto.FeeHeadStatuses[id] = "Deleted";
			}
		}
		dto.ExpenseCategoryName = await ReadExpenseNameAsync(dto.ExpenseCategoryId) ??
			(dto.ExpenseCategoryId == recorded?.ExpenseCategoryId ? recorded?.ExpenseCategoryName : null);
		dto.DefaultPayingBankAccountName = await ReadBankNameAsync(dto.DefaultPayingBankAccountId) ??
			(dto.DefaultPayingBankAccountId == recorded?.DefaultPayingBankAccountId ? recorded?.DefaultPayingBankAccountName : null);
		if (dto.Status == "Active" && latest != null && latest.Status == "Active" &&
			latest.AcademicYearId == dto.AcademicYearId && latest.VersionNumber == dto.Version)
			dto.CurrentVersionId = latest.Id;
		else
			await CurrentPolicyVersionLookup.PopulateAsync(versionRepository, "refund", new[] { dto }, AsyncExecuter);
	}

	private sealed record FeeHeadDisplay(Guid Id, string Name, bool IsActive);

	private async Task<List<FeeHeadDisplay>> ReadFeeHeadNamesAsync(List<Guid> ids) =>
		await AsyncExecuter.ToListAsync((await FeeHeads.GetQueryableAsync())
			.Where(x => Enumerable.Contains(ids, x.Id)).Select(x => new FeeHeadDisplay(x.Id, x.Name, x.IsActive)));

	private async Task<string?> ReadExpenseNameAsync(Guid? id) => id.HasValue
		? await AsyncExecuter.FirstOrDefaultAsync((await ExpenseCategories.GetQueryableAsync())
			.Where(x => x.Id == id.Value).Select(x => x.Name)) : null;

	private async Task<string?> ReadBankNameAsync(Guid? id)
	{
		if (!id.HasValue) return null;
		var bank = await AsyncExecuter.FirstOrDefaultAsync((await BankAccounts.GetQueryableAsync())
			.Where(x => x.Id == id.Value).Select(x => new { x.BankName, x.AccountNumber }));
		return bank == null ? null : MaskBankName(bank.BankName, bank.AccountNumber);
	}

	private static string MaskBankName(string bankName, string accountNumber) =>
		$"{bankName} • {accountNumber[^Math.Min(4, accountNumber.Length)..]}";

	private static void EnsureConcurrency(RefundPolicy entity, string? concurrencyStamp)
	{
		if (string.IsNullOrWhiteSpace(concurrencyStamp))
			throw new BusinessException(RefundPolicyErrorCodes.ConcurrencyStampRequired);
		if (!string.Equals(entity.ConcurrencyStamp, concurrencyStamp, StringComparison.Ordinal))
			throw new BusinessException(RefundPolicyErrorCodes.ConcurrencyConflict);
	}

	private static RefundPolicyStatus ParseListStatus(string value) => value.Trim().ToLowerInvariant() switch
	{
		"draft" => RefundPolicyStatus.Draft,
		"active" => RefundPolicyStatus.Active,
		"archived" => RefundPolicyStatus.Archived,
		_ => throw new BusinessException(RefundPolicyErrorCodes.InvalidStatus)
	};
}
