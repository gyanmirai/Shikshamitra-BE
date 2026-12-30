using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Charges;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.Settings.ChargeCategories;
using ShikshaMitra.Finance.Fees.Settings.Dtos;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance;
using ShikshaMitra.Transport;
using System;
using ShikshaMitra.Finance.Audit;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Uow;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.Settings;

[RemoteService(false)]
public partial class ChargeCategoryAppService(
	IRepository<ChargeCategory, Guid> chargeCategoryRepository,
	IRepository<Charge, Guid> chargeRepository,
	IRepository<ChargeRequest, Guid> chargeRequestRepository,
	IRepository<TransportFeeConfiguration, Guid> transportConfigurations,
	IRepository<TransportFeeDue, Guid> transportDues,
	IRepository<TransactionCategory, Guid> transactionCategoryRepository,
	IRepository<AccountHead, Guid> accountHeadRepository,
	ITransactionCategoryReferenceLock referenceLock,
	ChargeRoutingUsageManager chargeRoutingUsage,
	TransportChargeCategoryReferences transportCategoryReferences,
	FinanceScopeAccessService financeScopeAccessService
) : ApplicationService, IChargeCategoryAppService
{
	private Task<FinanceAuditWriteResult> AuditSettingAsync(ChargeCategory chargeCategory, string summary) =>
		LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(chargeCategory.AcademicYearId,
			FinanceAuditEntityTypes.ChargeCategory, chargeCategory.Id, chargeCategory.Name, FinanceAuditActions.Update, summary);

	[UnitOfWork(isTransactional: true)]
    public async Task<ChargeCategoryResponse> CreateAsync(Guid academicYearId, CreateChargeCategoryRequest input)
    {
		await financeScopeAccessService.EnsureAcademicContextAccessibleAsync(academicYearId, null, null, null, null);
		var (incomeCategory, accountHead) = await ValidateAccountingMappingAsync(academicYearId, input.IncomeCategoryId);
		// Check for duplicate name within the same academic year
		var existingCategory = await chargeCategoryRepository.AnyAsync(x => x.AcademicYearId == academicYearId &&
			x.Name == input.Name && !x.SupersededAt.HasValue);

		if (existingCategory)
		{
			throw new BusinessException("A charge category with the same name already exists for this academic year.");
		}

		var chargeCategory = new ChargeCategory(
            GuidGenerator.Create(),
			CurrentTenant.Id,
			academicYearId,
            input.Name,
            input.IsApprovalRequired,
            input.Description
        );
		chargeCategory.SetAccountingMapping(incomeCategory.Id, accountHead?.Id);

        await chargeCategoryRepository.InsertAsync(chargeCategory);
		await AuditSettingAsync(chargeCategory, "Charge category created.");

		return await ToResponseAsync(chargeCategory);
    }

    public async Task<PaginatedChargeCategoryResponse> GetListAsync(Guid academicYearId, int page = 1, int pageSize = 10, string? search = null, bool? isActive = null, string? filters = null)
    {
		var tableQuery = ListFilter.Parse(filters);
		if (!await financeScopeAccessService.IsAcademicContextAccessibleAsync(academicYearId, null, null, null, null))
			return new PaginatedChargeCategoryResponse { CurrentPage = page, PageSize = pageSize, Items = [] };
        var query = await chargeCategoryRepository.GetQueryableAsync();

        query = query.Where(x => x.AcademicYearId == academicYearId && !x.SupersededAt.HasValue);

        if (isActive.HasValue)
        {
            query = query.Where(x => x.IsActive == isActive.Value);
        }

        if (!search.IsNullOrWhiteSpace())
        {
            var text = search!.Trim().ToLowerInvariant();
            var incomeQuery = await transactionCategoryRepository.GetQueryableAsync();
            var matchingIncomeIds = await AsyncExecuter.ToListAsync(incomeQuery
                .Where(x => x.AcademicYearId == academicYearId && x.CategoryType == TransactionType.Income && x.Name.ToLower().Contains(text))
                .Select(x => x.Id));
            // Accounting links live in ABP ExtraProperties and cannot be translated as CLR properties.
            // Resolve matching category IDs within the already year/status-filtered tenant query, before pagination.
            var categoryIds = Array.Empty<Guid>();
            if (matchingIncomeIds.Count > 0)
            {
                var matchingIncomeSet = matchingIncomeIds.ToHashSet();
                var yearCategories = await AsyncExecuter.ToListAsync(query.Select(x => new { x.Id, x.ExtraProperties }));
                categoryIds = yearCategories.Where(x =>
                        Guid.TryParse(x.ExtraProperties.GetValueOrDefault("ChargeIncomeCategoryId")?.ToString(), out var incomeId) &&
                        matchingIncomeSet.Contains(incomeId))
                    .Select(x => x.Id).ToArray();
            }
            query = query.Where(x => x.Name.ToLower().Contains(text) ||
                (x.Description != null && x.Description.ToLower().Contains(text)) || Enumerable.Contains(categoryIds, x.Id));
        }

        query = await ApplyListFiltersAsync(query, tableQuery);
		var totalCount = await AsyncExecuter.CountAsync(query);

		var items = await AsyncExecuter.ToListAsync(ListPage(query, page, pageSize));

		var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
		var labels = await LoadAccountingLabelsAsync(items);
		var responses = items.Select(item => MapResponse(item, labels)).ToList();

        return new PaginatedChargeCategoryResponse
        {
            TotalCount = totalCount,
            CurrentPage = page,
            PageSize = pageSize,
            TotalPages = totalPages,
			Items = responses
        };
    }

	private static IQueryable<ChargeCategory> ListPage(IQueryable<ChargeCategory> query, int page, int pageSize) =>
		query.OrderByDescending(x => x.CreationTime).ThenBy(x => x.Id).Skip((page - 1) * pageSize).Take(pageSize);

	public static async Task PrepareListPlansAsync(IQueryable<ChargeCategory> categories,
		IQueryable<TransactionCategory> income, IQueryable<AccountHead> accounts, CancellationToken token)
	{
		var academicYearId = Guid.Empty;
		Guid[] ids = [Guid.Empty];
		await FeeSettingsQueryPreparation.PrepareAsync(ListPage(categories.Where(x =>
			x.AcademicYearId == academicYearId && !x.SupersededAt.HasValue), 1, 10), token);
		await FeeSettingsQueryPreparation.PrepareAsync(IncomeLabels(income, ids), token);
		await FeeSettingsQueryPreparation.PrepareAsync(AccountLabels(accounts, ids), token);
	}

    public async Task<ChargeCategoryResponse> GetAsync(Guid id)
    {
        var chargeCategory = await chargeCategoryRepository.GetAsync(id);
		await financeScopeAccessService.EnsureAcademicContextAccessibleAsync(chargeCategory.AcademicYearId, null, null, null, null);
		return await ToResponseAsync(chargeCategory);
    }

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ChargeCategory.Edit)]
	[UnitOfWork(isTransactional: true)]
    public async Task<ChargeCategoryResponse> UpdateAsync(Guid id, UpdateChargeCategoryRequest input)
    {
		await referenceLock.AcquireAsync();
        var chargeCategory = await chargeCategoryRepository.GetAsync(id);
		await financeScopeAccessService.EnsureAcademicContextAccessibleAsync(chargeCategory.AcademicYearId, null, null, null, null);
		chargeCategory.EnsureCurrentVersion();
		ExistingUsePlan? existingUses = null;
		var reason = input.ChangeReason?.Trim();
		if (input.UpdateExistingUses)
		{
			if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
				throw new BusinessException(FinanceChargeErrorCodes.ChargeCategoryVersionChangeReasonRequired);
			existingUses = await BuildExistingUsePlanAsync(chargeCategory);
			if (!existingUses.HasAnyWritePermission)
				throw new AbpAuthorizationException();
			if (existingUses.Count == 0 || existingUses.Count != input.ExpectedExistingUseCount ||
				!string.Equals(existingUses.Token, input.ExistingUsesToken, StringComparison.Ordinal))
				throw new BusinessException(FinanceChargeErrorCodes.ChargeCategoryVersionImpactChanged);
		}

		var (incomeCategory, accountHead) = await ValidateAccountingMappingAsync(
			chargeCategory.AcademicYearId, input.IncomeCategoryId);
		var existingCategory = await chargeCategoryRepository.AnyAsync(x => x.AcademicYearId == chargeCategory.AcademicYearId &&
			x.Name == input.Name && x.Id != id && !x.SupersededAt.HasValue);

		if (existingCategory)
		{
			throw new BusinessException("A charge category with the same name already exists for this academic year.");
		}

		var updatedAt = DateTimeOffset.UtcNow;
		var revision = chargeCategory.CreateRevision(GuidGenerator.Create(), input.Name, input.IsApprovalRequired,
			input.Description, incomeCategory.Id, accountHead?.Id, updatedAt);
		// Save the predecessor first to release the current-family index inside this transaction.
		await chargeCategoryRepository.UpdateAsync(chargeCategory, autoSave: true);
		await chargeCategoryRepository.InsertAsync(revision, autoSave: true);
		if (existingUses != null)
		{
			await UpdateStudentChargeLabelsAsync(chargeCategory, revision, existingUses.StudentCharges, updatedAt, reason!);
		}
		await AuditSettingAsync(revision, "Charge category updated.");
		return await ToResponseAsync(revision);
    }

	[UnitOfWork(isTransactional: true)]
	public async Task<ChargeCategoryResponse> UpdateStatusAsync(Guid id, UpdateChargeCategoryStatusRequest input)
	{
		await referenceLock.AcquireAsync();
		var category = await chargeCategoryRepository.GetAsync(id);
		await financeScopeAccessService.EnsureAcademicContextAccessibleAsync(category.AcademicYearId, null, null, null, null);
		category.EnsureCurrentVersion();
		if (!input.IsActive && string.IsNullOrWhiteSpace(input.Reason))
			throw new UserFriendlyException("A deactivation reason is required.");
		if (input.IsActive)
			await ValidateAccountingMappingAsync(category.AcademicYearId,
				category.IncomeCategoryId ?? Guid.Empty);
		category.SetStatus(input.IsActive, CurrentUser.Id, input.Reason);
		await chargeCategoryRepository.UpdateAsync(category, autoSave: true);
		await AuditSettingAsync(category, "Charge category status changed.");
		return await ToResponseAsync(category);
	}

	[Authorize]
	public async Task<ChargeCategoryUsageResponse> GetUsageAsync(Guid id)
	{
		if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ChargeCategory.Delete))
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ChargeCategory.ChangeStatus);
		var category = await chargeCategoryRepository.GetAsync(id);
		await financeScopeAccessService.EnsureAcademicContextAccessibleAsync(category.AcademicYearId, null, null, null, null);
		var lines = await GetChargeLinesAsync(id);
		var studentLines = lines.Where(x => x.StudentId.HasValue);
		var usage = new ChargeCategoryUsageResponse
		{
			CategoryId = category.Id,
			CategoryName = category.Name,
			HasOpenCharges = await chargeRoutingUsage.HasOpenChargesAsync(chargeCategoryId: id),
			ChargeCount = await GetChargeCountAsync(id, lines),
			HasProtectedReferences = await HasProtectedCategoryReferencesAsync(category),
			StudentAssignmentCount = await AsyncExecuter.CountAsync(studentLines)
		};
		if (usage.StudentAssignmentCount > 0 &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Charges.View))
		{
			var scopedStudents = await financeScopeAccessService.GetScopedStudentIdsQueryAsync();
			usage.ChargeNames = await AsyncExecuter.ToListAsync(studentLines
				.Where(x => scopedStudents.Contains(x.StudentId!.Value))
				.Select(x => x.ChargeName).Distinct().OrderBy(x => x).Take(10));
		}
		return usage;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ChargeCategory.Edit)]
	public async Task<ChargeCategoryVersionImpactResponse> GetVersionImpactAsync(Guid id)
	{
		var category = await chargeCategoryRepository.GetAsync(id);
		await financeScopeAccessService.EnsureAcademicContextAccessibleAsync(category.AcademicYearId, null, null, null, null);
		var impact = new ChargeCategoryVersionImpactResponse();
		var familyIds = (await chargeCategoryRepository.GetQueryableAsync()).FindFamilyVersionIds(id);
		var plan = await BuildExistingUsePlanAsync(category);
		if (plan.HasVisibleStudentCharges)
			impact.UsageAreas.Add("Student charges");
		impact.UpdatableStudentChargeCount = plan.StudentCharges.Count;
		impact.ExistingUsesToken = plan.Count > 0 ? plan.Token : null;
		var activeConfigurationCount = plan.VisibleConfigurations.Count(row => row.IsActive);
		AddConfigurationUsage(impact.UsageAreas, activeConfigurationCount, "published");
		AddConfigurationUsage(impact.UsageAreas, plan.VisibleConfigurations.Count - activeConfigurationCount, "inactive");

		if (await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View))
		{
			var dues = (await transportDues.GetQueryableAsync())
				.Where(x => familyIds.Contains(x.ChargeCategoryId) && x.AcademicYearId == category.AcademicYearId)
				.Select(x => x.AcademicMediumId);
			if (await HasVisibleTransportUseAsync(dues, category.AcademicYearId))
				impact.UsageAreas.Add("Transport dues");
		}
		return impact;
	}

	private static void AddConfigurationUsage(List<string> usages, int count, string status)
	{
		if (count > 0)
			usages.Add($"{count} {status} Transport fee configuration{(count == 1 ? "" : "s")}");
	}

	private async Task<bool> HasVisibleTransportUseAsync(IQueryable<Guid> media, Guid yearId)
	{
		foreach (var mediumId in await AsyncExecuter.ToListAsync(media.Distinct()))
		{
			if (await transportCategoryReferences.CanAccessMediumAsync(mediumId, yearId))
				return true;
		}
		return false;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ChargeCategory.Delete)]
	[UnitOfWork(isTransactional: true)]
	public async Task DeleteAsync(Guid id)
	{
		// Charge creation takes the same lock before it resolves the category.
		await referenceLock.AcquireAsync();
		var category = await chargeCategoryRepository.GetAsync(id);
		await financeScopeAccessService.EnsureAcademicContextAccessibleAsync(category.AcademicYearId, null, null, null, null);
		category.EnsureCurrentVersion();
		var chargeCount = await GetChargeCountAsync(id, await GetChargeLinesAsync(id));
		if (chargeCount > 0 || await HasProtectedCategoryReferencesAsync(category))
			throw new BusinessException(FinanceChargeErrorCodes.ChargeCategoryInUse)
				.WithData("CategoryName", category.Name)
				.WithData("ChargeCount", chargeCount);

		await chargeCategoryRepository.DeleteAsync(category, autoSave: true);
		await AuditSettingAsync(category, "Charge category deleted.");
	}

	private async Task<bool> HasProtectedCategoryReferencesAsync(ChargeCategory category) =>
		category.SupersededAt.HasValue || category.VersionNumber > 1 ||
		await transportConfigurations.AnyAsync(x => x.ChargeCategoryId == category.Id) ||
		await transportDues.AnyAsync(x => x.ChargeCategoryId == category.Id);

	private async Task<IQueryable<Charge>> GetChargeLinesAsync(Guid id) =>
		(await chargeRepository.GetQueryableAsync()).Where(x => x.ChargeCategoryId == id);

	private async Task<int> GetChargeCountAsync(Guid id, IQueryable<Charge> lines)
	{
		var requests = await chargeRequestRepository.GetQueryableAsync();
		return await AsyncExecuter.CountAsync(requests.Where(x => x.ChargeCategoryId == id).Select(x => x.Id)
			.Union(lines.Select(x => x.ChargeRequestId)));
	}

	private async Task<(TransactionCategory Category, AccountHead? AccountHead)> ValidateAccountingMappingAsync(
		Guid academicYearId, Guid incomeCategoryId)
	{
		await referenceLock.AcquireAsync();
		var category = await transactionCategoryRepository.FindAsync(incomeCategoryId);
		if (category is null || category.AcademicYearId != academicYearId ||
			category.CategoryType != TransactionType.Income || !category.IsActive)
			throw new BusinessException(FinanceChargeErrorCodes.ChargeCategoryAccountingInvalid);
		return (category, null);
	}

	private async Task<ChargeCategoryResponse> ToResponseAsync(ChargeCategory category)
	{
		return MapResponse(category, await LoadAccountingLabelsAsync([category]));
	}
}
