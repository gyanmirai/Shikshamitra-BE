using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Settings.Dtos;
using ShikshaMitra.Finance.Accounts.Settings.TransactionCategories.Dtos;
using ShikshaMitra.Finance.Accounts.Transactions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Finance.Accounts.Settings;

public partial class TransactionCategoryAppService
{
	private sealed record DisplayTarget(Guid VersionId, Guid TransactionId);
	private sealed record DisplayImpact(bool CanWrite, bool HasVisibleTransactions,
		IReadOnlyList<DisplayTarget> Targets, string Token);

	public async Task<TransactionCategoryVersionImpactResponse> GetVersionImpactAsync(Guid id, TransactionType categoryType)
	{
		await CheckPermissionAsync(categoryType, "Edit");
		var category = await categoryRepository.GetAsync(id);
		await EnsureScopeAsync(category.AcademicYearId);
		EnsureCategoryType(category, categoryType);
		category.EnsureUserEditable();
		category.EnsureCurrentVersion();
		var impact = await BuildDisplayImpactAsync(category, categoryType);
		var versions = await categoryRepository.GetListAsync(row => row.RevisionFamilyId == category.RevisionFamilyId);
		var usageAreas = (await MapPageAsync(versions)).SelectMany(row => row.UsageAreas)
			.Where(area => !string.Equals(area, "Transactions", StringComparison.Ordinal))
			.Distinct(StringComparer.Ordinal).ToList();
		if (impact.HasVisibleTransactions)
			usageAreas.Insert(0, "Transactions");
		return new TransactionCategoryVersionImpactResponse
		{
			UsageAreas = usageAreas,
			UpdatableTransactionCount = impact.Targets.Count,
			ExistingUsesToken = impact.Targets.Count > 0 ? impact.Token : null
		};
	}

	private async Task<DisplayImpact> BuildDisplayImpactAsync(TransactionCategory category, TransactionType type)
	{
		var income = type == TransactionType.Income;
		var canView = await AuthorizationService.IsGrantedAsync(income
			? ShikshaMitraSubmodulePermissions.Finance.Accounts_IncomeTracking.View
			: ShikshaMitraSubmodulePermissions.Finance.Accounts_ExpenseTracking.View);
		if (!canView)
			return new DisplayImpact(false, false, [], string.Empty);
		// Accounts tracking uses its Add grant for updating an existing transaction as well as creating one.
		var canWrite = await AuthorizationService.IsGrantedAsync(income
			? ShikshaMitraSubmodulePermissions.Finance.Accounts_IncomeTracking.Add
			: ShikshaMitraSubmodulePermissions.Finance.Accounts_ExpenseTracking.Add);
		var studentIds = await financeScopeAccessService.GetScopedStudentIdsQueryAsync();
		var accountIds = await financeScopeAccessService.GetScopedFeeAccountIdsQueryAsync();
		var versions = (await categoryRepository.GetQueryableAsync()).Where(row =>
			row.RevisionFamilyId == category.RevisionFamilyId).Select(row => row.Id);
		var transactions = (await transactionRepository.GetQueryableAsync()).Where(transaction =>
			transaction.AcademicYearId == category.AcademicYearId && transaction.TransactionType == type &&
			versions.Contains(transaction.CategoryId));
		var visible = (await financeScopeAccessService.FilterPooledCashTransactionsAsync(transactions, category.AcademicYearId))
			.Where(transaction => transaction.FinanceFeeAccountId.HasValue
				? accountIds.Contains(transaction.FinanceFeeAccountId.Value)
				: !transaction.StudentId.HasValue || studentIds.Contains(transaction.StudentId.Value));
		var references = await AsyncExecuter.ToListAsync(transactions.Select(transaction => new
		{
			transaction.Id, transaction.CategoryId, transaction.IsConfirmed,
			Visible = visible.Any(row => row.Id == transaction.Id)
		}));
		// The label lives on the category version, so only versions exclusively used in scope can change.
		var targets = canWrite
			? references.GroupBy(row => row.CategoryId).Where(group => group.All(row => row.Visible))
				.SelectMany(group => group).Where(row => row.IsConfirmed)
				.Select(row => new DisplayTarget(row.CategoryId, row.Id)).OrderBy(row => row.TransactionId).ToArray()
			: [];
		var keys = targets.Select(row => $"{row.VersionId:N}/{row.TransactionId:N}");
		var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
			$"{category.Id:N}:{string.Join("|", keys)}")));
		return new DisplayImpact(canWrite, references.Any(row => row.Visible && row.IsConfirmed), targets, token);
	}

	private async Task UpdateExistingLabelsAsync(TransactionCategory revision, DisplayImpact impact,
		DateTimeOffset occurredAt, string reason)
	{
		var ids = impact.Targets.Select(target => target.VersionId).Distinct().ToArray();
		var versions = await categoryRepository.GetListAsync(row => Enumerable.Contains(ids, row.Id));
		foreach (var version in versions)
			version.UpdateTransactionDisplayName(revision, CurrentUser.Id, occurredAt, reason);
		await categoryRepository.UpdateManyAsync(versions, autoSave: true);
	}

	private async Task<PagedResultDto<AccountSettingVersionHistoryItemDto>> ReadFamilyHistoryAsync(
		TransactionCategory category, int skipCount, int maxResultCount)
	{
		var versions = (await categoryRepository.GetListAsync(row => row.RevisionFamilyId == category.RevisionFamilyId &&
			row.Version <= category.Version)).OrderByDescending(row => row.Version).ToArray();
		if (versions.Length <= 1)
			return await historyReader.ReadAsync<TransactionCategory>(category.Id, category.CreationTime,
				category.CreatorId, HistoryFields, skipCount, maxResultCount, category.Version);

		var revisions = versions.Take(versions.Length - 1);
		var details = revisions.Select((row, index) => new AccountSettingVersionHistoryItemDto
		{
			Id = row.Id,
			ChangeTime = row.CreationTime,
			ActorId = row.CreatorId,
			ChangeAction = "updated",
			VersionNumber = row.Version,
			ChangedFields = DescribeRevision(row, versions[index + 1])
		}).ToList();
		var skip = Math.Max(0, skipCount);
		var take = Math.Clamp(maxResultCount, 1, 100);
		var items = details.Skip(skip).Take(take).ToList();
		var original = versions[^1];
		var legacy = await historyReader.ReadAsync<TransactionCategory>(original.Id, original.CreationTime,
			original.CreatorId, HistoryFields, Math.Max(0, skip - details.Count), Math.Max(1, take - items.Count),
			original.Version);
		items.AddRange(legacy.Items.Take(take - items.Count));
		return new(details.Count + legacy.TotalCount, items);
	}

	private static List<AccountSettingVersionFieldChangeDto> DescribeRevision(TransactionCategory row, TransactionCategory previous)
	{
		var changes = new List<AccountSettingVersionFieldChangeDto>();
		void Add(string field, string? oldValue, string? newValue)
		{
			if (oldValue != newValue)
				changes.Add(new() { FieldName = field, OriginalValue = oldValue, NewValue = newValue });
		}
		Add(nameof(TransactionCategory.Name), previous.Name, row.Name);
		Add(nameof(TransactionCategory.Description), previous.Description, row.Description);
		Add(nameof(TransactionCategory.Tags), string.Join(", ", previous.Tags.Select(tag => tag.Value)),
			string.Join(", ", row.Tags.Select(tag => tag.Value)));
		Add(nameof(TransactionCategory.IsActive), previous.IsActive.ToString(), row.IsActive.ToString());
		Add("ChangeReason", null, row.RevisionReason);
		return changes;
	}
}
