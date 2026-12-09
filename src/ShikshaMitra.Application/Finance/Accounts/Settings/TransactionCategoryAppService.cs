using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Settings.Dtos;
using ShikshaMitra.Finance.Accounts.Settings.TransactionCategories.Dtos;
using ShikshaMitra.Finance.Accounts.Transactions;
using System;
using ShikshaMitra.Finance.Audit;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Volo.Abp.Validation;

namespace ShikshaMitra.Finance.Accounts.Settings;

[Authorize]
[RemoteService(false)]
public partial class TransactionCategoryAppService(
	IRepository<TransactionCategory, Guid> categoryRepository,
	IRepository<AccountHead, Guid> accountHeadRepository,
	IRepository<Transaction, Guid> transactionRepository,
	IRepository<FeeHead, Guid> feeHeadRepository,
	IRepository<ChargeCategory, Guid> chargeCategories,
	ITransactionCategoryReferenceLock referenceLock,
	IRepository<ShikshaMitra.Finance.Fees.Charges.ChargeRequest, Guid> chargeRequests,
 ChargeRoutingUsageManager chargeRoutingUsage,
 IRepository<ShikshaMitra.Domain.Finance.Policies.FinancePolicyVersion, Guid> policyVersions,
 IRepository<ShikshaMitra.Finance.Fees.FeeRefund.FeeRefundRequest, Guid> refunds,
 IRepository<ShikshaMitra.Domain.Finance.Policies.CollectionPolicy, Guid> collectionPolicies,
 IRepository<ShikshaMitra.Domain.Finance.Policies.RefundPolicy, Guid> refundPolicies,
 FinanceScopeAccessService financeScopeAccessService,
	AccountSettingVersionHistoryReader historyReader) : ApplicationService, ITransactionCategoryAppService
{
	private static readonly IReadOnlySet<string> HistoryFields = new HashSet<string>
	{
		nameof(TransactionCategory.Code), nameof(TransactionCategory.Name),
		nameof(TransactionCategory.Description), nameof(TransactionCategory.DefaultAccountHeadId),
		nameof(TransactionCategory.EffectiveFrom), nameof(TransactionCategory.EffectiveTo),
		nameof(TransactionCategory.IsActive), nameof(TransactionCategory.DeactivationReason)
	};

	public async Task<List<AccountHeadOptionDto>> GetAccountHeadOptionsAsync(Guid academicYearId, TransactionType categoryType)
	{
		var add = categoryType == TransactionType.Income
			? ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_IncomeCategory.Add
			: ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_ExpenseCategory.Add;
		var edit = categoryType == TransactionType.Income
			? ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_IncomeCategory.Edit
			: ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_ExpenseCategory.Edit;
		if (!await AuthorizationService.IsGrantedAsync(add)) await AuthorizationService.CheckAsync(edit);
		if (!await financeScopeAccessService.IsAcademicContextAccessibleAsync(academicYearId, null, null, null, null)) return [];
		return [];
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<TransactionCategoryResponse> CreateAsync(Guid academicYearId,
		CreateTransactionCategoryRequest input, TransactionType categoryType)
	{
		await CheckPermissionAsync(categoryType, "Add");
		if (academicYearId == Guid.Empty)
		{
			throw new AbpValidationException("An academic year is required.",
				[new ValidationResult("Select an academic year.", [nameof(academicYearId)])]);
		}

		await EnsureScopeAsync(academicYearId);
		await referenceLock.AcquireAsync();
		var id = GuidGenerator.Create();
		var code = id.ToString("N").ToUpperInvariant();
		await EnsureUniqueAsync(academicYearId, categoryType, code, input.Name);
		var entity = new TransactionCategory(id, CurrentTenant.Id, academicYearId,
			categoryType, input.Name, input.Description, input.Tags, true, code);
		await categoryRepository.InsertAsync(entity, autoSave: true);
		await AuditCategoryAsync(entity, categoryType, FinanceAuditActions.Create);
		return await MapAsync(entity);
	}

	public async Task<PaginatedTransactionCategoryResponse> GetListAsync(Guid academicYearId,
		TransactionType categoryType, int page = 1, int pageSize = 10, string? search = null,
		bool includeInactive = true, string? filters = null)
	{
		await CheckPermissionAsync(categoryType, "View");
		var tableQuery = ListFilter.Parse(filters);
		if (page < 1 || pageSize is < 1 or > 100) throw new BusinessException("Finance:Accounts:Settings:InvalidPaging");
		if (!await financeScopeAccessService.IsAcademicContextAccessibleAsync(academicYearId, null, null, null, null))
			return new PaginatedTransactionCategoryResponse { TotalCount = 0, CurrentPage = page, PageSize = pageSize, TotalPages = 0, Items = [] };
		var query = await categoryRepository.GetQueryableAsync();
		query = from category in query
			where category.AcademicYearId == academicYearId && category.CategoryType == categoryType &&
				!category.SupersededAt.HasValue
			let normalizedName = category.Name.Trim().ToUpper()
			where normalizedName != "NONE"
			select category;
		if (!includeInactive) query = query.Where(x => x.IsActive);
		if (!string.IsNullOrWhiteSpace(search))
		{
			var term = search.Trim().ToUpperInvariant();
			query = query.Where(x => (x.NormalizedCode != null && x.NormalizedCode.Contains(term)) ||
				(x.NormalizedName != null && x.NormalizedName.Contains(term)) || x.Name.ToUpper().Contains(term));
		}
		query = ListFilter.Apply(query, tableQuery);
		var total = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query.OrderBy(x => x.Name)
			.Skip((page - 1) * pageSize).Take(pageSize));
		var items = await MapPageAsync(rows);
		return new PaginatedTransactionCategoryResponse
		{
			TotalCount = total, CurrentPage = page, PageSize = pageSize,
			TotalPages = (int)Math.Ceiling(total / (double)pageSize), Items = items
		};
	}

	public async Task<TransactionCategoryResponse> GetAsync(Guid id, TransactionType categoryType)
	{
		await CheckPermissionAsync(categoryType, "View");
		var entity = await categoryRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		EnsureCategoryType(entity, categoryType);
		return await MapAsync(entity);
	}

	public async Task<PagedResultDto<AccountSettingVersionHistoryItemDto>> GetVersionHistoryAsync(
		Guid id, TransactionType categoryType, int skipCount = 0, int maxResultCount = 50)
	{
		await CheckPermissionAsync(categoryType, "View");
		var entity = await categoryRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		EnsureCategoryType(entity, categoryType);
		return await ReadFamilyHistoryAsync(entity, skipCount, maxResultCount);
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<TransactionCategoryResponse> UpdateAsync(Guid id,
		UpdateTransactionCategoryRequest input, TransactionType categoryType)
	{
		await CheckPermissionAsync(categoryType, "Edit");
		await referenceLock.AcquireAsync();
		var entity = await categoryRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		EnsureCategoryType(entity, categoryType);
		entity.EnsureUserEditable();
		entity.EnsureCurrentVersion();
		EnsureConcurrency(entity, input.ConcurrencyStamp);
		DisplayImpact? impact = null;
		var reason = input.ChangeReason?.Trim();
		if (input.UpdateExistingUses)
		{
			if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
				throw new BusinessException(AccountSettingErrorCodes.CategoryVersionChangeReasonRequired);
			impact = await BuildDisplayImpactAsync(entity, categoryType);
			if (!impact.CanWrite)
				throw new AbpAuthorizationException();
			if (impact.Targets.Count == 0 || impact.Targets.Count != input.ExpectedExistingUseCount ||
				!string.Equals(impact.Token, input.ExistingUsesToken, StringComparison.Ordinal))
				throw new BusinessException(AccountSettingErrorCodes.CategoryVersionImpactChanged);
		}

		var code = entity.Code ?? id.ToString("N").ToUpperInvariant();
		await EnsureUniqueAsync(entity.AcademicYearId, categoryType, code, input.Name, id);
		var occurredAt = DateTimeOffset.UtcNow;
		var revision = entity.CreateRevision(GuidGenerator.Create(), input.Name, input.Description, input.Tags,
			code, categoryType, occurredAt, impact != null ? reason : null);
		// Free the unique current row and business keys before inserting the successor, within the same transaction.
		await categoryRepository.UpdateAsync(entity, autoSave: true);
		await categoryRepository.InsertAsync(revision, autoSave: true);
		if (impact != null)
			await UpdateExistingLabelsAsync(revision, impact, occurredAt, reason!);
		await AuditCategoryAsync(revision, categoryType, FinanceAuditActions.Update);
		return await MapAsync(revision);
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<TransactionCategoryResponse> UpdateStatusAsync(Guid id,
		AccountSettingStatusUpdateRequest input, TransactionType categoryType)
	{
		await CheckPermissionAsync(categoryType, "ChangeStatus");
		await referenceLock.AcquireAsync();
		var entity = await categoryRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		EnsureCategoryType(entity, categoryType);
		entity.EnsureUserEditable();
		entity.EnsureCurrentVersion();
		EnsureConcurrency(entity, input.ConcurrencyStamp);
		if (!input.IsActive && await IsConfiguredForFuturePaymentsAsync(id))
			throw new BusinessException(AccountSettingErrorCodes.CategoryInUse)
				.WithData("Reason", "Remap active Fee Heads, policies, and open charges before deactivating this category.");
		if (input.IsActive) entity.Activate(); else entity.Deactivate(input.DeactivationReason ?? string.Empty);
		await categoryRepository.UpdateAsync(entity, autoSave: true);
		await AuditCategoryAsync(entity, categoryType, FinanceAuditActions.Update);
		return await MapAsync(entity);
	}

	[UnitOfWork(isTransactional: true)]
	public async Task DeleteAsync(Guid id, TransactionType categoryType)
	{
		await CheckPermissionAsync(categoryType, "Delete");
		await referenceLock.AcquireAsync();
		var entity = await categoryRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		EnsureCategoryType(entity, categoryType);
		entity.EnsureUserEditable();
		entity.EnsureCurrentVersion();
		if (entity.RevisionFamilyId != entity.Id)
			throw new BusinessException(AccountSettingErrorCodes.CategoryInUse).WithData("Reason", "Used by category version history.");
		var blockedReason = categoryType == TransactionType.Income || !entity.IsActive
			? await GetDeletionBlockedReasonAsync(id)
			: null;
		if (blockedReason != null)
			throw new BusinessException(AccountSettingErrorCodes.CategoryInUse).WithData("Reason", blockedReason);
		if (entity.IsActive)
			throw new BusinessException(AccountSettingErrorCodes.ActiveRecordCannotBeDeleted);
		await categoryRepository.DeleteAsync(entity, autoSave: true);
		await AuditCategoryAsync(entity, categoryType, FinanceAuditActions.Delete);
	}

	private Task<FinanceAuditWriteResult> AuditCategoryAsync(TransactionCategory category, TransactionType type, string action) =>
		LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(category.AcademicYearId,
			type == TransactionType.Income ? FinanceAuditEntityTypes.IncomeCategory : FinanceAuditEntityTypes.ExpenseCategory,
			category.Id, category.Name, action, "Account category changed.");

	private Task EnsureScopeAsync(Guid academicYearId) =>
		financeScopeAccessService.EnsureAcademicContextAccessibleAsync(academicYearId, null, null, null, null);

	private async Task EnsureUniqueAsync(Guid academicYearId, TransactionType type, string code,
		string name, Guid? excludingId = null)
	{
		var normalizedCode = AccountSettingConsts.NormalizeCode(code);
		var normalizedName = AccountSettingConsts.NormalizeName(name);
		if (await categoryRepository.AnyAsync(x => x.AcademicYearId == academicYearId && x.CategoryType == type &&
			!x.SupersededAt.HasValue && x.NormalizedCode == normalizedCode && (!excludingId.HasValue || x.Id != excludingId.Value)))
			throw new BusinessException(AccountSettingErrorCodes.DuplicateCode).WithData("Code", code);
		if (await categoryRepository.AnyAsync(x => x.AcademicYearId == academicYearId && x.CategoryType == type &&
			!x.SupersededAt.HasValue && ((x.NormalizedName != null && x.NormalizedName == normalizedName) || x.Name.ToUpper() == normalizedName) &&
			(!excludingId.HasValue || x.Id != excludingId.Value)))
			throw new BusinessException(AccountSettingErrorCodes.DuplicateName).WithData("Name", name);
	}

	private async Task<string?> GetDeletionBlockedReasonAsync(Guid id)
	{
		if (await transactionRepository.AnyAsync(x => x.CategoryId == id)) return "Used by transactions.";
		if (await feeHeadRepository.AnyAsync(x => x.IncomeCategoryId == id)) return "Used by fee heads.";
		if (await chargeRequests.AnyAsync(x => x.IncomeCategoryId == id)) return "Used by charge requests.";
		if (await refunds.AnyAsync(x => x.ExpenseCategoryId == id)) return "Used by refund requests.";
		if (await collectionPolicies.AnyAsync(x => x.LateFeeIncomeCategoryId == id)) return "Used by collection policies.";
		if (await refundPolicies.AnyAsync(x => x.ExpenseCategoryId == id)) return "Used by refund policies.";
		if (await policyVersions.AnyAsync(x => x.SnapshotJson.Contains(id.ToString()))) return "Used by policy versions.";
		// Charge Category routing is an ABP ExtraProperty, not a mapped SQL member.
		var configuredCharges = await chargeCategories.GetListAsync();
		return configuredCharges.Any(x => x.IncomeCategoryId == id) ? "Used by charge categories." : null;
	}

 private async Task<bool> IsConfiguredForFuturePaymentsAsync(Guid id)
 {
   if (await feeHeadRepository.AnyAsync(x=>x.IncomeCategoryId == id && x.IsActive) ||
       await collectionPolicies.AnyAsync(x=>x.LateFeeIncomeCategoryId == id && x.Status == ShikshaMitra.Domain.Finance.Policies.CollectionPolicyStatus.Active) ||
       await refundPolicies.AnyAsync(x=>x.ExpenseCategoryId == id && x.Status == ShikshaMitra.Domain.Finance.Policies.RefundPolicyStatus.Active)) return true;
   return await chargeRoutingUsage.HasOpenChargesAsync(categoryId: id);
 }

	private async Task<TransactionCategoryResponse> MapAsync(TransactionCategory entity)
	{
		var account = entity.DefaultAccountHeadId.HasValue ? await accountHeadRepository.FindAsync(entity.DefaultAccountHeadId.Value) : null;
		var blockedReason = entity.IsSystemCategory
			? "None is a built-in category and cannot be changed or deleted."
			: await GetDeletionBlockedReasonAsync(entity.Id);
		return Map(entity, account?.Name, blockedReason);
	}

	private static TransactionCategoryResponse Map(TransactionCategory entity, string? accountName, string? blockedReason)
	{
		if (entity.RevisionFamilyId != entity.Id || entity.SupersededAt.HasValue)
			blockedReason ??= "Used by category version history.";
		return new TransactionCategoryResponse
		{
			Id = entity.Id, AcademicYearId = entity.AcademicYearId, Code = entity.Code,
			Name = entity.Name, Description = entity.Description, Tags = entity.Tags.Select(x => x.Value).ToList(),
			DefaultAccountHeadId = entity.DefaultAccountHeadId, DefaultAccountHeadName = accountName,
			EffectiveFrom = entity.EffectiveFrom, EffectiveTo = entity.EffectiveTo,
			IsActive = entity.IsActive, DeactivationReason = entity.DeactivationReason,
			IsSystemCategory = entity.IsSystemCategory,
			Version = entity.Version, ConcurrencyStamp = entity.ConcurrencyStamp,
			RevisionFamilyId = entity.RevisionFamilyId, IsCurrentVersion = !entity.SupersededAt.HasValue,
			IsUsedInDownstream = !entity.IsSystemCategory && blockedReason != null,
			DeletionBlockedReason = blockedReason ?? (entity.IsActive
				? "Deactivate this category before deleting it." : null),
			CanDelete = blockedReason == null && !entity.IsActive
		};
	}


    private async Task<List<TransactionCategoryResponse>> MapPageAsync(List<TransactionCategory> rows)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Where(x => !x.IsSystemCategory).Select(x => x.Id).ToArray();
        var usage = new Dictionary<Guid, List<string>>();
        var blockers = new Dictionary<Guid, List<string>>();
        void Record(HashSet<Guid> referenced, string area) => SettingsUsageBatch.Record(usage, referenced, area);
        if (ids.Length > 0)
        {
            Record(await SettingsUsageBatch.ReadAsync((await transactionRepository.GetQueryableAsync()).Select(x => (Guid?)x.CategoryId), ids, AsyncExecuter), "Transactions");
            Record(await SettingsUsageBatch.ReadAsync((await feeHeadRepository.GetQueryableAsync()).Select(x => (Guid?)x.IncomeCategoryId), ids, AsyncExecuter), "Fee heads");
            Record(await SettingsUsageBatch.ReadAsync((await chargeRequests.GetQueryableAsync()).Select(x => (Guid?)x.IncomeCategoryId), ids, AsyncExecuter), "Charge requests");
            Record(await SettingsUsageBatch.ReadAsync((await refunds.GetQueryableAsync()).Select(x => (Guid?)x.ExpenseCategoryId), ids, AsyncExecuter), "Refund requests");
            Record(await SettingsUsageBatch.ReadAsync((await collectionPolicies.GetQueryableAsync()).Select(x => (Guid?)x.LateFeeIncomeCategoryId), ids, AsyncExecuter), "Collection policies");
            Record(await SettingsUsageBatch.ReadAsync((await refundPolicies.GetQueryableAsync()).Select(x => (Guid?)x.ExpenseCategoryId), ids, AsyncExecuter), "Refund policies");
            Record(await SettingsUsageBatch.ReadPolicyUsageAsync(await policyVersions.GetQueryableAsync(), ids, AsyncExecuter), "Policy versions");
            // ExtraProperties has no mapped category reference; read it once per page.
            var configuredCharges = await chargeCategories.GetListAsync();
            Record(configuredCharges.Where(x => x.IncomeCategoryId.HasValue && Enumerable.Contains(ids, x.IncomeCategoryId.Value)).Select(x => x.IncomeCategoryId!.Value).ToHashSet(), "Charge categories");
        }
        var activeIds = rows.Where(x => x.IsActive && !x.IsSystemCategory).Select(x => x.Id).ToArray();
        if (activeIds.Length > 0)
        {
            SettingsUsageBatch.Record(blockers, await SettingsUsageBatch.ReadAsync(
                (await feeHeadRepository.GetQueryableAsync()).Where(x => x.IsActive).Select(x => (Guid?)x.IncomeCategoryId), activeIds, AsyncExecuter), "Active fee heads");
            SettingsUsageBatch.Record(blockers, await SettingsUsageBatch.ReadAsync(
                (await collectionPolicies.GetQueryableAsync()).Where(x => x.Status == ShikshaMitra.Domain.Finance.Policies.CollectionPolicyStatus.Active)
                    .Select(x => (Guid?)x.LateFeeIncomeCategoryId), activeIds, AsyncExecuter), "Active collection policies");
            SettingsUsageBatch.Record(blockers, await SettingsUsageBatch.ReadAsync(
                (await refundPolicies.GetQueryableAsync()).Where(x => x.Status == ShikshaMitra.Domain.Finance.Policies.RefundPolicyStatus.Active)
                    .Select(x => (Guid?)x.ExpenseCategoryId), activeIds, AsyncExecuter), "Active refund policies");
            SettingsUsageBatch.Record(blockers, (await chargeRoutingUsage.GetOpenIncomeCategoryIdsAsync(activeIds))
                .OfType<Guid>(), "Open charges");
        }
        var headIds = rows.Where(x => x.DefaultAccountHeadId.HasValue).Select(x => x.DefaultAccountHeadId!.Value).Distinct().ToArray();
        var heads = await AsyncExecuter.ToListAsync((await accountHeadRepository.GetQueryableAsync()).Where(x => Enumerable.Contains(headIds, x.Id)).Select(x => new { x.Id, x.Name }));
        var names = heads.ToDictionary(x => x.Id, x => x.Name);
        return rows.Select(row =>
        {
            var areas = usage.GetValueOrDefault(row.Id) ?? [];
            var reason = row.IsSystemCategory ? "None is a built-in category and cannot be changed or deleted."
                : areas.Count > 0 ? $"Used by {areas[0].ToLowerInvariant()}." : null;
            var response = Map(row, row.DefaultAccountHeadId.HasValue ? names.GetValueOrDefault(row.DefaultAccountHeadId.Value) : null, reason);
            response.UsageAreas = areas;
            response.DeactivationBlockers = blockers.GetValueOrDefault(row.Id) ?? [];
            return response;
        }).ToList();
    }

	private async Task CheckPermissionAsync(TransactionType type, string action)
	{
		var root = type == TransactionType.Income ? "Finance.Accounts.Settings.IncomeCategory" : "Finance.Accounts.Settings.ExpenseCategory";
		await AuthorizationService.CheckAsync($"{root}.{action}");
	}

	private static void EnsureCategoryType(TransactionCategory entity, TransactionType expected)
	{
		if (entity.CategoryType.HasValue && entity.CategoryType.Value != expected)
			throw new BusinessException("ShikshaMitra:TransactionCategoryTypeMismatch");
	}

	private static void EnsureConcurrency(TransactionCategory entity, string? stamp)
	{
		if (string.IsNullOrWhiteSpace(stamp)) throw new BusinessException(AccountSettingErrorCodes.ConcurrencyStampRequired);
		if (!string.Equals(entity.ConcurrencyStamp, stamp, StringComparison.Ordinal))
			throw new AbpDbConcurrencyException($"Transaction Category {entity.Id} was modified by another user.");
	}
}
