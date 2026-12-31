using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.CashManagement;
using ShikshaMitra.Finance.Accounts.Settings.Dtos;
using System;
using ShikshaMitra.Finance.Audit;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Accounts.Settings;

[Authorize]
[RemoteService(false)]
public partial class BankAccountAppService(
	IRepository<BankAccount, Guid> bankAccountRepository,
	IRepository<AccountHead, Guid> accountHeadRepository,
	IRepository<ShikshaMitra.Finance.Fees.FeeRefund.FeeRefundRequest, Guid> refundRequestRepository,
	IRepository<ShikshaMitra.Finance.Fees.FeeRefund.FeeRefundAccountingEntry, Guid> refundAccountingRepository,
	IRepository<ShikshaMitra.Finance.Accounts.Posting.PaymentDestinationRule, Guid> destinationRuleRepository,
 IRepository<ShikshaMitra.Domain.Finance.Policies.FinancePolicyVersion, Guid> policyVersions,
 IRepository<ShikshaMitra.Domain.Finance.Policies.RefundPolicy, Guid> refundPolicies,
 IRepository<ShikshaMitra.Finance.Fees.FeeCollection.PaymentMethodRecord, Guid> payments,
 IRepository<ShikshaMitra.Finance.Accounts.Incomes.Transaction, Guid> transactions,
 IRepository<CashCollection, Guid> cashCollections,
 FinanceScopeAccessService financeScopeAccessService,
	AccountSettingVersionHistoryReader historyReader) : ApplicationService, IBankAccountAppService
{
	private static readonly IReadOnlySet<string> HistoryFields = new HashSet<string>
	{
		nameof(BankAccount.Code), nameof(BankAccount.AccountHeadId), nameof(BankAccount.BankName),
		nameof(BankAccount.BranchName), nameof(BankAccount.BranchAddress),
		nameof(BankAccount.AccountHolderName), nameof(BankAccount.AccountType),
		nameof(BankAccount.Purpose), nameof(BankAccount.EffectiveFrom), nameof(BankAccount.EffectiveTo),
		nameof(BankAccount.OpeningBalance), nameof(BankAccount.IsActive), nameof(BankAccount.IsDefault), nameof(BankAccount.DeactivationReason)
	};

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.Add)]
	[UnitOfWork(isTransactional: true)]
	public async Task<BankAccountResponse> CreateAsync(Guid academicYearId, CreateBankAccountRequest input)
	{
		await EnsureScopeAsync(academicYearId);
		ValidateDocument(input.Document);
		var id = GuidGenerator.Create();
		var code = string.IsNullOrWhiteSpace(input.Code) ? id.ToString("N") : input.Code.Trim();
		await EnsureUniqueAsync(academicYearId, code, null, input.AccountNumber);
		var entity = new BankAccount(id, academicYearId, input.BankName,
			input.BranchName, input.BranchAddress, input.AccountHolderName, input.AccountType,
			input.AccountNumber, input.Purpose, input.IfscCode, input.UpiId, true, CurrentTenant.Id,
			code, null, input.EffectiveFrom, input.EffectiveTo,
			isDefault: await FindDefaultAsync(academicYearId) is null);
		if (input.OpeningBalance is { } openingBalance) entity.SetOpeningBalance(openingBalance);
		try
		{
			await bankAccountRepository.InsertAsync(entity, autoSave: true);
		}
		catch (Exception exception) when (GetUniqueConflict(exception, code) is { } conflict)
		{
			throw conflict;
		}
		var document = await SaveDocumentAsync(entity.Id, input.Document, remove: false, isNew: true);
		await AuditBankAccountAsync(entity, FinanceAuditActions.Create,
			input.Document != null ? "Bank account created with a supporting document." : null);
		// This ID was generated and inserted in the current transaction and has no downstream uses.
		var response = Map(entity, includeSensitive: true, headName: null, used: false);
		response.Document = document;
		return response;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.View)]
	public async Task<PaginatedBankAccountResponse> GetListAsync(Guid academicYearId, int page = 1,
		int pageSize = 10, string? search = null, bool includeInactive = true, string? filters = null)
	{
		var tableQuery = ListFilter.Parse(filters);
		if (page < 1 || pageSize is < 1 or > 100) throw new BusinessException("Finance:Accounts:Settings:InvalidPaging");
		if (!await financeScopeAccessService.IsAcademicContextAccessibleAsync(academicYearId, null, null, null, null))
			return new PaginatedBankAccountResponse { TotalCount = 0, CurrentPage = page, PageSize = pageSize, TotalPages = 0, Items = [] };
		var query = await bankAccountRepository.GetQueryableAsync();
		query = query.Where(x => x.AcademicYearId == academicYearId);
		if (!includeInactive) query = query.Where(x => x.IsActive);
		if (!string.IsNullOrWhiteSpace(search))
		{
			var term = search.Trim().ToUpperInvariant();
			query = query.Where(x => (x.NormalizedCode != null && x.NormalizedCode.Contains(term)) ||
				x.BankName.ToUpper().Contains(term) || x.BranchName.ToUpper().Contains(term) ||
				x.AccountHolderName.ToUpper().Contains(term));
		}
		query = await ApplyListFiltersAsync(query, tableQuery);
		var total = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query.OrderBy(x => x.BankName)
			.Skip((page - 1) * pageSize).Take(pageSize));
		var items = await MapPageAsync(rows);
		return new PaginatedBankAccountResponse
		{
			TotalCount = total, CurrentPage = page, PageSize = pageSize,
			TotalPages = (int)Math.Ceiling(total / (double)pageSize), Items = items
		};
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.View)]
	public async Task<BankAccountResponse> GetAsync(Guid id)
	{
		var entity = await bankAccountRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		var response = await MapAsync(entity, includeSensitive: true);
		response.Document = await ReadDocumentInfoAsync(entity.Id);
		return response;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.View)]
	public async Task<PagedResultDto<AccountSettingVersionHistoryItemDto>> GetVersionHistoryAsync(
		Guid id, int skipCount = 0, int maxResultCount = 50)
	{
		var entity = await bankAccountRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		return await historyReader.ReadAsync<BankAccount>(id, entity.CreationTime, entity.CreatorId,
			HistoryFields, skipCount, maxResultCount, entity.Version);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.Edit)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.Serializable)]
	public async Task<BankAccountResponse> UpdateAsync(Guid id, UpdateBankAccountRequest input)
	{
		var entity = await bankAccountRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		EnsureConcurrency(entity, input.ConcurrencyStamp);
		if (input.RemoveDocument && input.Document != null)
			throw new UserFriendlyException("Choose either a replacement document or removal.");
		ValidateDocument(input.Document);
		var accountNumber = input.AccountNumber.Trim();
		var ifscCode = input.IfscCode.Trim();
		var upiId = string.IsNullOrWhiteSpace(input.UpiId) ? null : input.UpiId.Trim();
		var used = await IsUsedAsync(id);
		if (used &&
			(!string.Equals(entity.AccountNumber, accountNumber, StringComparison.Ordinal) ||
             !string.Equals(entity.IfscCode, ifscCode, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(entity.UpiId, upiId, StringComparison.OrdinalIgnoreCase)))
			throw new BusinessException(AccountSettingErrorCodes.BankAccountInUse);
		var previousName = entity.BankName;
		var previousVersion = entity.Version;
		var plan = input.UpdateExistingUses ? await RequireBankLabelUsePlanAsync(entity, input) : null;
		var code = string.IsNullOrWhiteSpace(input.Code) ? entity.Code ?? entity.Id.ToString("N") : input.Code.Trim();
		await EnsureUniqueAsync(entity.AcademicYearId, code, entity.AccountHeadId, accountNumber, id);
		entity.Update(code, entity.AccountHeadId, input.BankName, input.BranchName,
			input.BranchAddress, input.AccountHolderName, input.AccountType, accountNumber,
			input.Purpose, ifscCode, upiId, input.EffectiveFrom, input.EffectiveTo);
		if (input.OpeningBalance is { } openingBalance) entity.SetOpeningBalance(openingBalance);
		if (plan != null)
			await ApplyBankLabelUsePlanAsync(entity, plan, previousName, previousVersion, input.ExistingUsesChangeReason!.Trim());
		try
		{
			await bankAccountRepository.UpdateAsync(entity, autoSave: true);
		}
		catch (Exception exception) when (GetUniqueConflict(exception, code) is { } conflict)
		{
			throw conflict;
		}
		var document = await SaveDocumentAsync(entity.Id, input.Document, input.RemoveDocument);
		await AuditBankAccountAsync(entity, FinanceAuditActions.Update,
			input.Document != null ? "Bank account settings and supporting document updated." :
			input.RemoveDocument ? "Bank account settings updated and supporting document removed." : null);
		var response = await MapAsync(entity, includeSensitive: true, used);
		response.Document = input.Document == null && !input.RemoveDocument
			? await ReadDocumentInfoAsync(entity.Id) : document;
		return response;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.ChangeStatus)]
	public async Task<BankAccountResponse> UpdateStatusAsync(Guid id, AccountSettingStatusUpdateRequest input)
	{
		var entity = await bankAccountRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		EnsureConcurrency(entity, input.ConcurrencyStamp);
		if (input.IsActive)
			entity.Activate(await FindDefaultAsync(entity.AcademicYearId) is null);
		else
			entity.Deactivate(input.DeactivationReason ?? string.Empty);
		await SaveDefaultChangeAsync(entity);
		await AuditBankAccountAsync(entity, FinanceAuditActions.Update);
		return await MapAsync(entity, includeSensitive: false);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.Edit)]
	[UnitOfWork(isTransactional: true)]
	public async Task<BankAccountResponse> SetDefaultAsync(Guid id, SetDefaultBankAccountRequest input)
	{
		var entity = await bankAccountRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		EnsureConcurrency(entity, input.ConcurrencyStamp);
		if (!entity.IsDefault)
		{
			if (!entity.IsActive)
				throw new BusinessException(AccountSettingErrorCodes.BankDefaultRequiresActive);
			var previous = await FindDefaultAsync(entity.AcademicYearId);
			if (previous is not null)
			{
				previous.SetDefault(false);
				// Flush the old default first inside the same transaction to satisfy the unique index.
				await bankAccountRepository.UpdateAsync(previous, autoSave: true);
			}
			entity.SetDefault(true);
			await SaveDefaultChangeAsync(entity);
			await AuditBankAccountAsync(entity, FinanceAuditActions.Update);
		}
		return await MapAsync(entity, includeSensitive: false);
	}

	private Task<BankAccount?> FindDefaultAsync(Guid year) =>
		bankAccountRepository.FirstOrDefaultAsync(x =>
			x.TenantId == CurrentTenant.Id && x.AcademicYearId == year && x.IsDefault && !x.IsDeleted);

	private async Task SaveDefaultChangeAsync(BankAccount entity)
	{
		try
		{
			await bankAccountRepository.UpdateAsync(entity, autoSave: true);
		}
		catch (Exception exception) when (GetUniqueConflict(exception, entity.Code ?? "") is { } conflict)
		{
			throw conflict;
		}
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.Delete)]
	[UnitOfWork(isTransactional: true)]
	public async Task DeleteAsync(Guid id)
	{
		var entity = await bankAccountRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		if (entity.IsActive) throw new BusinessException(AccountSettingErrorCodes.ActiveRecordCannotBeDeleted);
		if (await IsUsedAsync(id)) throw new BusinessException(AccountSettingErrorCodes.BankAccountInUse);
		await bankAccountRepository.DeleteAsync(entity, autoSave: true);
		await AuditBankAccountAsync(entity, FinanceAuditActions.Delete);
	}

	private Task<FinanceAuditWriteResult> AuditBankAccountAsync(BankAccount entity, string action, string? description = null) =>
		LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(entity.AcademicYearId,
			FinanceAuditEntityTypes.BankAccount, entity.Id, entity.BankName, action, description ?? "Bank account settings changed.");

	private async Task EnsureDocumentScopeAsync(Guid id)
	{
		var entity = await bankAccountRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
	}

	private Task EnsureScopeAsync(Guid academicYearId) =>
		financeScopeAccessService.EnsureAcademicContextAccessibleAsync(academicYearId, null, null, null, null);

	private static readonly string[] DirectUsageAreas =
	[
		"Refund settlements", "Refund requests", "Refund accounting entries", "Payment destination rules",
		"Refund policies", "Fee payments", "Account transactions", "Cash collections"
	];
	private sealed class BankUsageReference
	{
		public Guid BankId { get; init; }
		public int Area { get; init; }
	}

	private static IQueryable<BankUsageReference> ReferencesInPage(IQueryable<Guid?> references, Guid[] ids, int area) =>
		references.Where(id => id.HasValue && Enumerable.Contains(ids, id.Value))
			.Select(id => new BankUsageReference { BankId = id!.Value, Area = area }).Distinct();

	private async Task<IQueryable<BankUsageReference>> DirectUsageReferencesAsync(Guid[] ids)
	{
		var requests = await refundRequestRepository.GetQueryableAsync();
		return ReferencesInPage(requests.SelectMany(x => x.Settlements).Select(x => (Guid?)x.BankAccountId), ids, 0)
			.Concat(ReferencesInPage(requests.Select(x => (Guid?)x.PayingBankAccountId), ids, 1))
			.Concat(ReferencesInPage((await refundAccountingRepository.GetQueryableAsync()).Select(x => (Guid?)x.BankAccountId), ids, 2))
			.Concat(ReferencesInPage((await destinationRuleRepository.GetQueryableAsync()).Select(x => (Guid?)x.BankAccountId), ids, 3))
			.Concat(ReferencesInPage((await refundPolicies.GetQueryableAsync()).Select(x => (Guid?)x.DefaultPayingBankAccountId), ids, 4))
			.Concat(ReferencesInPage((await payments.GetQueryableAsync()).Select(x => (Guid?)x.BankAccountId), ids, 5))
			.Concat(ReferencesInPage((await transactions.GetQueryableAsync()).Select(x => (Guid?)x.BankAccountId), ids, 6))
			.Concat(ReferencesInPage((await cashCollections.GetQueryableAsync()).Select(x => x.BankAccountId), ids, 7));
	}

	private async Task<bool> IsUsedAsync(Guid id)
	{
		// An existence check does not need the usage-area projection used by the list.
		var requests = await refundRequestRepository.GetQueryableAsync();
		var references = requests.Where(x => x.Settlements.Any(s => s.BankAccountId == id)).Select(x => x.Id)
			.Concat((await refundAccountingRepository.GetQueryableAsync()).Where(x => x.BankAccountId == id).Select(x => x.Id))
			.Concat((await destinationRuleRepository.GetQueryableAsync()).Where(x => x.BankAccountId == id).Select(x => x.Id))
			.Concat((await refundPolicies.GetQueryableAsync()).Where(x => x.DefaultPayingBankAccountId == id).Select(x => x.Id))
			.Concat(requests.Where(x => x.PayingBankAccountId == id).Select(x => x.Id))
			.Concat((await payments.GetQueryableAsync()).Where(x => x.BankAccountId == id).Select(x => x.Id))
			.Concat((await transactions.GetQueryableAsync()).Where(x => x.BankAccountId == id).Select(x => x.Id))
			.Concat((await cashCollections.GetQueryableAsync()).Where(x => x.BankAccountId == id).Select(x => x.Id));
		return await AsyncExecuter.AnyAsync(references) ||
			await policyVersions.AnyAsync(x => x.SnapshotJson.Contains(id.ToString()));
	}

	private async Task EnsureUniqueAsync(Guid academicYearId, string code, Guid? accountHeadId,
		string accountNumber, Guid? excludingId = null)
	{
		var normalizedCode = AccountSettingConsts.NormalizeCode(code);
		var query = (await bankAccountRepository.GetQueryableAsync()).Where(x => x.AcademicYearId == academicYearId &&
			(!excludingId.HasValue || x.Id != excludingId.Value));
		var conflicts = await AsyncExecuter.ToListAsync(query.Where(x => x.NormalizedCode == normalizedCode ||
			(accountHeadId.HasValue && x.AccountHeadId == accountHeadId) || x.AccountNumber == accountNumber)
			.Select(x => new
			{
				Code = x.NormalizedCode == normalizedCode,
				Head = accountHeadId.HasValue && x.AccountHeadId == accountHeadId,
				Number = x.AccountNumber == accountNumber
			}));
		if (conflicts.Any(x => x.Code))
			throw new BusinessException(AccountSettingErrorCodes.DuplicateCode).WithData("Code", code);
		if (conflicts.Any(x => x.Head))
			throw new BusinessException(AccountSettingErrorCodes.BankAccountHeadAlreadyAssigned);
		if (conflicts.Any(x => x.Number))
			throw new BusinessException(AccountSettingErrorCodes.DuplicateName).WithData("Field", "AccountNumber");
	}

	private static Exception? GetUniqueConflict(Exception exception, string code)
	{
		for (Exception? cause = exception; cause != null; cause = cause.InnerException)
		{
			if (cause is DbException { SqlState: "23505" })
			{
				return (cause.GetType().GetProperty("ConstraintName")?.GetValue(cause) as string) switch
				{
					"IX_Finance_BankAccounts_TenantId_AcademicYearId_AccountNumber" =>
						new BusinessException(AccountSettingErrorCodes.DuplicateName).WithData("Field", "AccountNumber"),
					"IX_Finance_BankAccounts_TenantId_AcademicYearId_NormalizedCode" =>
						new BusinessException(AccountSettingErrorCodes.DuplicateCode).WithData("Code", code),
					"IX_Finance_BankAccounts_TenantDefault" or "IX_Finance_BankAccounts_HostDefault" =>
						new AbpDbConcurrencyException("The academic year's default bank account changed.", exception),
					_ => null
				};
			}
		}

		return null;
	}

	private async Task<BankAccountResponse> MapAsync(BankAccount entity, bool includeSensitive, bool? used = null)
	{
		var head = entity.AccountHeadId.HasValue ? await accountHeadRepository.FindAsync(entity.AccountHeadId.Value) : null;
		return Map(entity, includeSensitive, head?.Name, used ?? await IsUsedAsync(entity.Id));
	}

	private static BankAccountResponse Map(BankAccount entity, bool includeSensitive, string? headName, bool used) => new BankAccountResponse
		{
			Id = entity.Id, AcademicYearId = entity.AcademicYearId, Code = entity.Code,
			AccountHeadId = entity.AccountHeadId, AccountHeadName = headName,
			BankName = entity.BankName, BranchName = entity.BranchName, BranchAddress = entity.BranchAddress,
			AccountHolderName = entity.AccountHolderName, AccountType = entity.AccountType,
			AccountNumber = includeSensitive ? entity.AccountNumber : null,
			MaskedAccountNumber = Mask(entity.AccountNumber), Purpose = entity.Purpose,
			IfscCode = includeSensitive ? entity.IfscCode : MaskIfsc(entity.IfscCode),
			UpiId = includeSensitive ? entity.UpiId : null,
			MaskedUpiId = MaskUpi(entity.UpiId),
			EffectiveFrom = entity.EffectiveFrom, EffectiveTo = entity.EffectiveTo,
			OpeningBalance = entity.OpeningBalance, IsActive = entity.IsActive, IsDefault = entity.IsDefault, DeactivationReason = entity.DeactivationReason,
			Version = entity.Version, ConcurrencyStamp = entity.ConcurrencyStamp,
			IsUsedInDownstream = used
		};


    private async Task<List<BankAccountResponse>> MapPageAsync(List<BankAccount> rows)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Select(x => x.Id).ToArray();
        var usage = new Dictionary<Guid, List<string>>();
        var references = await AsyncExecuter.ToListAsync(await DirectUsageReferencesAsync(ids));
        foreach (var area in references.GroupBy(reference => reference.Area).OrderBy(group => group.Key))
            SettingsUsageBatch.Record(usage, area.Select(reference => reference.BankId), DirectUsageAreas[area.Key]);
        SettingsUsageBatch.Record(usage, await SettingsUsageBatch.ReadPolicyUsageAsync(await policyVersions.GetQueryableAsync(), ids, AsyncExecuter), "Saved policy versions");
        var headIds = rows.Where(x => x.AccountHeadId.HasValue).Select(x => x.AccountHeadId!.Value).Distinct().ToArray();
        var names = headIds.Length == 0 ? new Dictionary<Guid, string>() :
            (await AsyncExecuter.ToListAsync((await accountHeadRepository.GetQueryableAsync())
                .Where(x => Enumerable.Contains(headIds, x.Id)).Select(x => new { x.Id, x.Name })))
            .ToDictionary(x => x.Id, x => x.Name);
        return rows.Select(row =>
        {
            var areas = usage.GetValueOrDefault(row.Id) ?? [];
            var response = Map(row, false, row.AccountHeadId.HasValue ? names.GetValueOrDefault(row.AccountHeadId.Value) : null, areas.Count > 0);
            response.UsageAreas = areas;
            return response;
        }).ToList();
    }

	private static string Mask(string value) => value.Length <= 4 ? value : new string('*', value.Length - 4) + value[^4..];
	private static string MaskIfsc(string value) => value.Length <= 4 ? value : value[..4] + new string('*', value.Length - 4);
	private static string? MaskUpi(string? value)
	{
		if (string.IsNullOrWhiteSpace(value)) return null;
		var separator = value.IndexOf('@');
		return separator < 0 ? "***" : $"***{value[separator..]}";
	}

	private static void EnsureConcurrency(BankAccount entity, string? stamp)
	{
		if (string.IsNullOrWhiteSpace(stamp)) throw new BusinessException(AccountSettingErrorCodes.ConcurrencyStampRequired);
		if (!string.Equals(entity.ConcurrencyStamp, stamp, StringComparison.Ordinal))
			throw new AbpDbConcurrencyException($"Bank Account {entity.Id} was modified by another user.");
	}
}
