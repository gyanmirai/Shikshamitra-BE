using System;
using ShikshaMitra.Finance.Audit;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.Managers;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Fees.Settings.Dtos;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Uow;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.Settings;

[Authorize]
[RemoteService(false)]
public partial class FeeCategoryAppService : ApplicationService, IFeeCategoryAppService
{
	private Task<FinanceAuditWriteResult> AuditSettingAsync(FeeCategory feeCategory, string summary) =>
		LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(feeCategory.AcademicYearId,
			FinanceAuditEntityTypes.FeeCategory, feeCategory.Id, feeCategory.Name, FinanceAuditActions.Update, summary);

	private const string ArchivePreservedFeeHeadStatusesProperty = "ArchivePreservedFeeHeadStatuses";

	private readonly IRepository<FeeCategory, Guid> feeCategoryRepository;
	private readonly IRepository<FeeHead, Guid> feeHeadRepository;
	private readonly IRepository<TransactionCategory, Guid> incomeCategoryRepository;
	private readonly IRepository<AccountHead, Guid> accountHeadRepository;
	private readonly FeeCategoryManager feeCategoryManager;
	private readonly FeeHeadAccountingManager accountingManager;
	private readonly FeeHeadDependencyQuery dependencyQuery;
	private readonly ITransactionCategoryReferenceLock referenceLock;

	public FeeCategoryAppService(
		IRepository<FeeCategory, Guid> feeCategoryRepository,
		IRepository<FeeHead, Guid> feeHeadRepository,
		IRepository<FeeStructure, Guid> feeStructureRepository,
		IRepository<TransactionCategory, Guid> incomeCategoryRepository,
		IRepository<AccountHead, Guid> accountHeadRepository,
		FeeCategoryManager feeCategoryManager,
		FeeHeadAccountingManager accountingManager,
		FeeHeadDependencyQuery dependencyQuery,
		ITransactionCategoryReferenceLock referenceLock
	)
	{
		this.feeCategoryRepository = feeCategoryRepository;
		this.feeHeadRepository = feeHeadRepository;
		_ = feeStructureRepository;
		this.incomeCategoryRepository = incomeCategoryRepository;
		this.accountHeadRepository = accountHeadRepository;
		this.feeCategoryManager = feeCategoryManager;
		this.accountingManager = accountingManager;
		this.dependencyQuery = dependencyQuery;
		this.referenceLock = referenceLock;
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<FeeCategoryResponse> CreateAsync(Guid academicYearId, FeeCategoryCreateRequest input)
	{
		await feeCategoryManager.EnsureNameIsUniqueAsync(academicYearId, input.Name);

		var feeCategory = new FeeCategory(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			academicYearId,
			input.Name.Trim(),
			input.Description
		);

		await feeCategoryRepository.InsertAsync(feeCategory);

		// All nested heads share this tenant's transaction lock and validated income categories.
		await referenceLock.AcquireAsync();
		var validatedIncomeCategories = new Dictionary<Guid, TransactionCategory>();
		var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var feeHeads = new List<FeeHead>();

		foreach (var headInput in input.FeeHeads)
		{
			await ValidateIncomeCategoryAsync(academicYearId, headInput.IncomeCategoryId, validatedIncomeCategories);
			var normalizedName = headInput.Name.Trim();
			if (!seenNames.Add(normalizedName))
			{
				throw new BusinessException(FinanceFeeCategoryErrorCodes.DuplicateFeeHeadName)
					.WithData("Name", normalizedName);
			}

			var feeHead = new FeeHead(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				academicYearId,
				feeCategory.Id,
				normalizedName,
				null, // Retired for newly created fee heads.
				headInput.IsConcessionApplied,
				headInput.Description,
				headInput.IncomeCategoryId
			);

			feeHeads.Add(feeHead);
		}

		foreach (var feeHead in feeHeads)
		{
			await feeHeadRepository.InsertAsync(feeHead);
		}

		await AuditSettingAsync(feeCategory, "Fee category created.");
		return await MapToResponseAsync(feeCategory, feeHeads, validatedIncomeCategories,
			feeHeads.Select(head => head.Id).ToHashSet());
	}

	private async Task ValidateIncomeCategoryAsync(Guid academicYearId, Guid incomeCategoryId,
		Dictionary<Guid, TransactionCategory> validatedIncomeCategories)
	{
		if (!validatedIncomeCategories.ContainsKey(incomeCategoryId))
		{
			var mapping = await accountingManager.GetValidMappingAsync(academicYearId, incomeCategoryId);
			validatedIncomeCategories.Add(incomeCategoryId, mapping.IncomeCategory);
		}
	}

	public async Task<FeeCategoryListResponse> GetListAsync(Guid academicYearId, string? search = null, int page = 1, int pageSize = 10, bool? isActive = null, string? filters = null, string? sortBy = null, string? sortDirection = null)
	{
		page = Math.Max(1, page);
		pageSize = Math.Clamp(pageSize, 1, 100);
		var query = await feeCategoryRepository.GetQueryableAsync();
		var headQuery = await feeHeadRepository.GetQueryableAsync();

		query = query.Where(x => x.AcademicYearId == academicYearId);

		if (isActive.HasValue)
		{
			query = query.Where(x => x.IsActive == isActive.Value);
		}

		if (!string.IsNullOrWhiteSpace(search))
		{
			var normalizedSearch = search.Trim().ToLower();
			query = query.Where(x => x.Name.ToLower().Contains(normalizedSearch));
		}

		if (!string.IsNullOrWhiteSpace(filters))
		{
			FeeCategoryTableFilter[] requestedFilters;
			try
			{
				requestedFilters = JsonSerializer.Deserialize<FeeCategoryTableFilter[]>(filters,
					new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
			}
			catch (JsonException)
			{
				throw new UserFriendlyException("Invalid fee category filters.");
			}
			if (requestedFilters.Length > 20)
				throw new UserFriendlyException("Too many fee category filters.");
			foreach (var filter in requestedFilters)
			{
				if (filter.Column is "name" or "description")
				{
					if (filter.Value.ValueKind != JsonValueKind.String || filter.Type is not ("contains" or "equals" or "startsWith" or "endsWith"))
						throw new UserFriendlyException("Invalid fee category text filter.");
					var value = (filter.Value.GetString() ?? string.Empty).Trim().ToLower();
					if (value.Length > 200)
						throw new UserFriendlyException("Fee category filter text is too long.");
					if (filter.Column == "name")
						query = filter.Type switch
						{
							"equals" => query.Where(x => x.Name.ToLower() == value),
							"startsWith" => query.Where(x => x.Name.ToLower().StartsWith(value)),
							"endsWith" => query.Where(x => x.Name.ToLower().EndsWith(value)),
							_ => query.Where(x => x.Name.ToLower().Contains(value))
						};
					else
						query = filter.Type switch
						{
							"equals" => query.Where(x => (x.Description ?? "").ToLower() == value),
							"startsWith" => query.Where(x => (x.Description ?? "").ToLower().StartsWith(value)),
							"endsWith" => query.Where(x => (x.Description ?? "").ToLower().EndsWith(value)),
							_ => query.Where(x => (x.Description ?? "").ToLower().Contains(value))
						};
				}
				else if (filter.Column == "totalFeeHeads")
				{
					if (filter.Type == "between" && filter.Value.ValueKind == JsonValueKind.Object &&
						filter.Value.TryGetProperty("min", out var minValue) && minValue.TryGetInt32(out var min) &&
						filter.Value.TryGetProperty("max", out var maxValue) && maxValue.TryGetInt32(out var max) && min <= max)
						query = query.Where(category => headQuery.Count(h => h.FeeCategoryId == category.Id) >= min && headQuery.Count(h => h.FeeCategoryId == category.Id) <= max);
					else if (filter.Value.ValueKind == JsonValueKind.Number && filter.Value.TryGetInt32(out var number) && number >= 0)
						query = filter.Type switch
						{
							"equals" => query.Where(category => headQuery.Count(h => h.FeeCategoryId == category.Id) == number),
							"greaterThan" => query.Where(category => headQuery.Count(h => h.FeeCategoryId == category.Id) > number),
							"lessThan" => query.Where(category => headQuery.Count(h => h.FeeCategoryId == category.Id) < number),
							_ => throw new UserFriendlyException("Invalid fee head count filter.")
						};
					else
						throw new UserFriendlyException("Invalid fee head count filter.");
				}
				else if (filter.Column == "isActive")
				{
					if (filter.Type != "equals")
						throw new UserFriendlyException("Invalid fee category status filter.");
					bool? expectedStatus = filter.Value.ValueKind switch
					{
						JsonValueKind.True => true,
						JsonValueKind.False => false,
						JsonValueKind.String when bool.TryParse(filter.Value.GetString(), out var parsed) => parsed,
						_ => null
					};
					if (!expectedStatus.HasValue)
						throw new UserFriendlyException("Invalid fee category status filter.");
					query = query.Where(x => x.IsActive == expectedStatus.Value);
				}
				else
					throw new UserFriendlyException("Unsupported fee category filter.");
			}
		}

		var totalCount = await feeCategoryRepository.AsyncExecuter.CountAsync(query);

		var descending = string.Equals(sortDirection, "desc", StringComparison.OrdinalIgnoreCase);
		query = sortBy switch
		{
			"name" => descending ? query.OrderByDescending(x => x.Name).ThenBy(x => x.Id) : query.OrderBy(x => x.Name).ThenBy(x => x.Id),
			"description" => descending ? query.OrderByDescending(x => x.Description).ThenBy(x => x.Id) : query.OrderBy(x => x.Description).ThenBy(x => x.Id),
			"totalFeeHeads" => descending ? query.OrderByDescending(x => headQuery.Count(h => h.FeeCategoryId == x.Id)).ThenBy(x => x.Id) : query.OrderBy(x => headQuery.Count(h => h.FeeCategoryId == x.Id)).ThenBy(x => x.Id),
			_ => query.OrderByDescending(x => x.CreationTime).ThenBy(x => x.Id)
		};
		var items = await AsyncExecuter.ToListAsync(FeeCategoryReadPlans.Page(query, page, pageSize));
		var categoryIds = items.Select(x => x.Id).ToArray();
		if (categoryIds.Length > 0)
		{
			var allHeads = await AsyncExecuter.ToListAsync(FeeCategoryReadPlans.Heads(headQuery,
				await feeCategoryRepository.GetQueryableAsync(),
				await incomeCategoryRepository.GetQueryableAsync(),
				await accountHeadRepository.GetQueryableAsync(), categoryIds));
			var dependencies = await dependencyQuery.GetAsync(allHeads.Select(x => x.Id));
			foreach (var head in allHeads)
			{
				head.Dependencies = dependencies[head.Id];
				head.IsUsedInDownstream = head.Dependencies.IsBlocked;
			}

			var headsByCategory = allHeads.ToLookup(x => x.FeeCategoryId);
			foreach (var category in items)
			{
				category.FeeHeads = headsByCategory[category.Id].ToList();
				category.IsUsedInDownstream = category.FeeHeads.Any(x => x.IsUsedInDownstream);
			}
		}

		return new FeeCategoryListResponse
		{
			TotalCount = totalCount,
			CurrentPage = page,
			PageSize = pageSize,
			TotalPages = (int)Math.Ceiling(totalCount / (double)pageSize),
			Items = items
		};
	}

	private sealed record FeeCategoryTableFilter(string Column, string Type, JsonElement Value);

	public async Task<FeeCategoryResponse> GetByIdAsync(Guid id)
	{
		var feeCategory = await feeCategoryRepository.GetAsync(id);
		var feeHeads = await feeHeadRepository.GetListAsync(x => x.FeeCategoryId == id);

		return await MapToResponseAsync(feeCategory, feeHeads);
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<FeeCategoryResponse> UpdateAsync(Guid id, FeeCategoryUpdateRequest input)
	{
		await referenceLock.AcquireAsync();
		var feeCategory = await feeCategoryRepository.GetAsync(id);

		await feeCategoryManager.EnsureNameIsUniqueAsync(feeCategory.AcademicYearId, input.Name, id);



		var existingHeads = await feeHeadRepository.GetListAsync(x => x.FeeCategoryId == id);
		var existingHeadsById = existingHeads.ToDictionary(x => x.Id);
		var unknownHeadIds = input.FeeHeads
			.Where(x => x.Id.HasValue && !existingHeadsById.ContainsKey(x.Id.Value))
			.Select(x => x.Id!.Value)
			.ToList();
		if (unknownHeadIds.Count > 0)
		{
			throw new BusinessException(FinanceFeeCategoryErrorCodes.InvalidFeeHeadReference)
				.WithData("Ids", string.Join(",", unknownHeadIds));
		}
		var incomingIds = input.FeeHeads.Where(x => x.Id.HasValue).Select(x => x.Id!.Value).ToHashSet();
		var removedHeads = existingHeads.Where(x => !incomingIds.Contains(x.Id)).ToList();
		// Only removals and income-category changes need dependency checks before the write.
		// The response still reads current dependencies for every retained head.
		var changedIncomeHeadIds = input.FeeHeads.Where(x => x.Id.HasValue &&
			existingHeadsById[x.Id.Value].IncomeCategoryId != x.IncomeCategoryId).Select(x => x.Id!.Value);
		var existingDependencies = await dependencyQuery.GetAsync(removedHeads.Select(x => x.Id).Concat(changedIncomeHeadIds));
		foreach (var removed in removedHeads)
		{
			var dependencies = existingDependencies[removed.Id];
			if (dependencies.IsBlocked)
				throw FeeHeadDependencyQuery.Blocked(FinanceFeeHeadErrorCodes.CannotDeleteInUse, removed.Name, dependencies);
		}
		feeCategory.Update(input.Name.Trim(), input.Description);
		await feeCategoryRepository.UpdateAsync(feeCategory);

		var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var resultHeads = new List<FeeHead>();
		var newHeadIds = new HashSet<Guid>();
		var validatedIncomeCategories = new Dictionary<Guid, TransactionCategory>();

		foreach (var headInput in input.FeeHeads)
		{
			await ValidateIncomeCategoryAsync(feeCategory.AcademicYearId, headInput.IncomeCategoryId, validatedIncomeCategories);
			var normalizedName = headInput.Name.Trim();
			if (!seenNames.Add(normalizedName))
			{
				throw new BusinessException(FinanceFeeCategoryErrorCodes.DuplicateFeeHeadName)
					.WithData("Name", normalizedName);
			}

			if (headInput.Id.HasValue && existingHeadsById.TryGetValue(headInput.Id.Value, out var existingHead))
			{
				if (existingHead.IncomeCategoryId != headInput.IncomeCategoryId && existingDependencies[existingHead.Id].IsBlocked)
				{
					throw new BusinessException(FinanceFeeHeadErrorCodes.IncomeCategoryChangeBlocked);
				}
				await feeCategoryManager.EnsureFeeHeadNameIsUniqueAsync(
					feeCategory.AcademicYearId, id, normalizedName, existingHead.Id);

				existingHead.Update(id, normalizedName, existingHead.Module, headInput.IsConcessionApplied,
					headInput.Description, headInput.IncomeCategoryId);
				await feeHeadRepository.UpdateAsync(existingHead);
				resultHeads.Add(existingHead);
			}
			else
			{
				await feeCategoryManager.EnsureFeeHeadNameIsUniqueAsync(feeCategory.AcademicYearId, id, normalizedName);

				var newHead = new FeeHead(
					GuidGenerator.Create(),
					CurrentTenant.Id,
					feeCategory.AcademicYearId,
					id,
					normalizedName,
					null, // Retired for newly created fee heads.
					headInput.IsConcessionApplied,
					headInput.Description,
					headInput.IncomeCategoryId
				);
				await feeHeadRepository.InsertAsync(newHead);
				resultHeads.Add(newHead);
				newHeadIds.Add(newHead.Id);
			}
		}

		if (removedHeads.Count > 0)
		{
			var removalDependencies = await dependencyQuery.GetAsync(removedHeads.Select(x => x.Id));
			foreach (var removedHead in removedHeads)
			{
				if (removalDependencies[removedHead.Id].IsBlocked)
					throw FeeHeadDependencyQuery.Blocked(FinanceFeeHeadErrorCodes.CannotDeleteInUse, removedHead.Name, removalDependencies[removedHead.Id]);
				await feeHeadRepository.DeleteAsync(removedHead);
			}
		}

		await AuditSettingAsync(feeCategory, "Fee category updated.");
		return await MapToResponseAsync(feeCategory, resultHeads, validatedIncomeCategories, newHeadIds);
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<MessageResponse> DeleteAsync(Guid id)
	{
		await referenceLock.AcquireAsync();
		var category = await feeCategoryRepository.GetAsync(id);
		var feeHeads = await feeHeadRepository.GetListAsync(x => x.FeeCategoryId == id);
		var usedIds = await GetUsedFeeHeadIdsAsync(feeHeads.Select(x => x.Id).ToList());

		if (usedIds.Count > 0)
		{
			throw new BusinessException(FinanceFeeCategoryErrorCodes.CannotDeleteInUse);
		}

		foreach (var feeHead in feeHeads)
		{
			await feeHeadRepository.DeleteAsync(feeHead);
		}

		await feeCategoryRepository.DeleteAsync(category);
		await AuditSettingAsync(category, "Fee category deleted.");

		return new MessageResponse
		{
			Message = "Fee category deleted successfully"
		};
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<FeeCategoryResponse> UpdateStatusAsync(Guid id, FeeCategoryStatusUpdateRequest input)
	{
		await referenceLock.AcquireAsync();
		var feeCategory = await feeCategoryRepository.GetAsync(id);
		var feeHeads = await feeHeadRepository.GetListAsync(x => x.FeeCategoryId == id);

		if (input.IsActive && !feeCategory.IsActive &&
			!feeCategory.GetProperty<bool>(ArchivePreservedFeeHeadStatusesProperty))
		{
			// Earlier archives deactivated every head. Keep those categories restorable.
			foreach (var feeHead in feeHeads.Where(x => !x.IsActive))
			{
				await accountingManager.GetValidMappingAsync(feeHead.AcademicYearId, feeHead.IncomeCategoryId);
				feeHead.SetActiveStatus(true, null);
				await feeHeadRepository.UpdateAsync(feeHead);
			}
		}

		if (feeCategory.IsActive != input.IsActive)
		{
			// Category status controls new setup choices. Existing references retain their fee heads.
			feeCategory.SetStatus(input.IsActive, input.DeactivationReason);
			if (!input.IsActive)
				feeCategory.SetProperty(ArchivePreservedFeeHeadStatusesProperty, true);
			await feeCategoryRepository.UpdateAsync(feeCategory);
			await AuditSettingAsync(feeCategory, "Fee category status changed.");
		}

		return await MapToResponseAsync(feeCategory, feeHeads);
	}

	private async Task<HashSet<Guid>> GetUsedFeeHeadIdsAsync(List<Guid> feeHeadIds)
	{
		if (feeHeadIds.Count == 0)
		{
			return new HashSet<Guid>();
		}

		return (await dependencyQuery.GetAsync(feeHeadIds)).Where(x => x.Value.IsBlocked).Select(x => x.Key).ToHashSet();
	}

}
