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
		nameof(BankAccount.IsActive), nameof(BankAccount.IsDefault), nameof(BankAccount.DeactivationReason)
	};

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.Add)]
	public async Task<BankAccountResponse> CreateAsync(Guid academicYearId, CreateBankAccountRequest input)
	{
		await EnsureScopeAsync(academicYearId);
		var id = GuidGenerator.Create();
		var code = string.IsNullOrWhiteSpace(input.Code) ? id.ToString("N") : input.Code.Trim();
		await EnsureUniqueAsync(academicYearId, code, null, input.AccountNumber);
		var entity = new BankAccount(id, academicYearId, input.BankName,
			input.BranchName, input.BranchAddress, input.AccountHolderName, input.AccountType,
			input.AccountNumber, input.Purpose, input.IfscCode, input.UpiId, true, CurrentTenant.Id,
			code, null, input.EffectiveFrom, input.EffectiveTo,
			isDefault: await FindDefaultAsync(academicYearId) is null);
		try
		{
			await bankAccountRepository.InsertAsync(entity, autoSave: true);
		}
		catch (Exception exception) when (GetUniqueConflict(exception, code) is { } conflict)
		{
			throw conflict;
		}
		await AuditBankAccountAsync(entity, FinanceAuditActions.Create);
		return await MapAsync(entity, includeSensitive: true);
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
		return await MapAsync(entity, includeSensitive: true);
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
		var accountNumber = input.AccountNumber.Trim();
		var ifscCode = input.IfscCode.Trim();
		var upiId = string.IsNullOrWhiteSpace(input.UpiId) ? null : input.UpiId.Trim();
		if (await IsUsedAsync(id) &&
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
		await AuditBankAccountAsync(entity, FinanceAuditActions.Update);
		return await MapAsync(entity, includeSensitive: true);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.ChangeStatus)]
	public async Task<BankAccountResponse> UpdateStatusAsync(Guid id, AccountSettingStatusUpdateRequest input)
	{
		var entity = await bankAccountRepository.GetAsync(id);
		await EnsureScopeAsync(entity.AcademicYearId);
		EnsureConcurrency(entity, input.ConcurrencyStamp);
		if (!input.IsActive && await IsConfiguredForFuturePaymentsAsync(id))
			throw new BusinessException(AccountSettingErrorCodes.BankAccountInUse);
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

	private Task<FinanceAuditWriteResult> AuditBankAccountAsync(BankAccount entity, string action) =>
		LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(entity.AcademicYearId,
			FinanceAuditEntityTypes.BankAccount, entity.Id, entity.BankName, action, "Bank account settings changed.");

	private Task EnsureScopeAsync(Guid academicYearId) =>
		financeScopeAccessService.EnsureAcademicContextAccessibleAsync(academicYearId, null, null, null, null);

 private async Task<bool> IsConfiguredForFuturePaymentsAsync(Guid id) =>
   await destinationRuleRepository.AnyAsync(x=>x.BankAccountId == id && x.IsActive) ||
       await refundPolicies.AnyAsync(x=>x.DefaultPayingBankAccountId == id && x.Status == ShikshaMitra.Domain.Finance.Policies.RefundPolicyStatus.Active) ||
       await refundRequestRepository.AnyAsync(x=>x.PayingBankAccountId == id && x.Status == ShikshaMitra.Finance.Fees.FeeRefund.FeeRefundStatus.Approved && !x.Settlements.Any());
	private async Task<bool> IsUsedAsync(Guid id) =>
		await refundRequestRepository.AnyAsync(x => x.Settlements.Any(s => s.BankAccountId == id)) ||
		await refundAccountingRepository.AnyAsync(x => x.BankAccountId == id) ||
		await destinationRuleRepository.AnyAsync(x => x.BankAccountId == id) ||
        await refundPolicies.AnyAsync(x => x.DefaultPayingBankAccountId == id) ||
        await refundRequestRepository.AnyAsync(x => x.PayingBankAccountId == id) ||
        await payments.AnyAsync(x => x.BankAccountId == id) ||
        await transactions.AnyAsync(x => x.BankAccountId == id) ||
        await cashCollections.AnyAsync(x => x.BankAccountId == id) ||
        await policyVersions.AnyAsync(x=>x.SnapshotJson.Contains(id.ToString()));

	private async Task EnsureUniqueAsync(Guid academicYearId, string code, Guid? accountHeadId,
		string accountNumber, Guid? excludingId = null)
	{
		var normalizedCode = AccountSettingConsts.NormalizeCode(code);
		if (await bankAccountRepository.AnyAsync(x => x.AcademicYearId == academicYearId &&
			x.NormalizedCode == normalizedCode && (!excludingId.HasValue || x.Id != excludingId.Value)))
			throw new BusinessException(AccountSettingErrorCodes.DuplicateCode).WithData("Code", code);
		if (accountHeadId.HasValue && await bankAccountRepository.AnyAsync(x => x.AcademicYearId == academicYearId &&
			x.AccountHeadId == accountHeadId && (!excludingId.HasValue || x.Id != excludingId.Value)))
			throw new BusinessException(AccountSettingErrorCodes.BankAccountHeadAlreadyAssigned);
		if (await bankAccountRepository.AnyAsync(x => x.AcademicYearId == academicYearId &&
			x.AccountNumber == accountNumber && (!excludingId.HasValue || x.Id != excludingId.Value)))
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

	private async Task<BankAccountResponse> MapAsync(BankAccount entity, bool includeSensitive)
	{
		var head = entity.AccountHeadId.HasValue ? await accountHeadRepository.FindAsync(entity.AccountHeadId.Value) : null;
		return Map(entity, includeSensitive, head?.Name, await IsUsedAsync(entity.Id));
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
			IsActive = entity.IsActive, IsDefault = entity.IsDefault, DeactivationReason = entity.DeactivationReason,
			Version = entity.Version, ConcurrencyStamp = entity.ConcurrencyStamp,
			IsUsedInDownstream = used
		};


    private async Task<List<BankAccountResponse>> MapPageAsync(List<BankAccount> rows)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Select(x => x.Id).ToArray();
        var usage = new Dictionary<Guid, List<string>>();
        var blockers = new Dictionary<Guid, List<string>>();
        void Record(Dictionary<Guid, List<string>> destination, HashSet<Guid> idsWithUsage, string label) =>
            SettingsUsageBatch.Record(destination, idsWithUsage, label);
        var requests = await refundRequestRepository.GetQueryableAsync();
        Record(usage, await SettingsUsageBatch.ReadAsync(requests.SelectMany(x => x.Settlements).Select(x => (Guid?)x.BankAccountId), ids, AsyncExecuter), "Refund settlements");
        Record(usage, await SettingsUsageBatch.ReadAsync(requests.Select(x => (Guid?)x.PayingBankAccountId), ids, AsyncExecuter), "Refund requests");
        Record(usage, await SettingsUsageBatch.ReadAsync((await refundAccountingRepository.GetQueryableAsync()).Select(x => (Guid?)x.BankAccountId), ids, AsyncExecuter), "Refund accounting entries");
        Record(usage, await SettingsUsageBatch.ReadAsync((await destinationRuleRepository.GetQueryableAsync()).Select(x => (Guid?)x.BankAccountId), ids, AsyncExecuter), "Payment destination rules");
        Record(usage, await SettingsUsageBatch.ReadAsync((await refundPolicies.GetQueryableAsync()).Select(x => (Guid?)x.DefaultPayingBankAccountId), ids, AsyncExecuter), "Refund policies");
        Record(usage, await SettingsUsageBatch.ReadAsync((await payments.GetQueryableAsync()).Select(x => (Guid?)x.BankAccountId), ids, AsyncExecuter), "Fee payments");
        Record(usage, await SettingsUsageBatch.ReadAsync((await transactions.GetQueryableAsync()).Select(x => (Guid?)x.BankAccountId), ids, AsyncExecuter), "Account transactions");
        Record(usage, await SettingsUsageBatch.ReadAsync((await cashCollections.GetQueryableAsync()).Select(x => x.BankAccountId), ids, AsyncExecuter), "Cash collections");
        Record(usage, await SettingsUsageBatch.ReadPolicyUsageAsync(await policyVersions.GetQueryableAsync(), ids, AsyncExecuter), "Saved policy versions");
        var activeIds = rows.Where(x => x.IsActive).Select(x => x.Id).ToArray();
        if (activeIds.Length > 0)
        {
            Record(blockers, await SettingsUsageBatch.ReadAsync((await destinationRuleRepository.GetQueryableAsync())
                .Where(x => x.IsActive).Select(x => (Guid?)x.BankAccountId), activeIds, AsyncExecuter), "Active payment destination rules");
            Record(blockers, await SettingsUsageBatch.ReadAsync((await refundPolicies.GetQueryableAsync())
                .Where(x => x.Status == ShikshaMitra.Domain.Finance.Policies.RefundPolicyStatus.Active)
                .Select(x => (Guid?)x.DefaultPayingBankAccountId), activeIds, AsyncExecuter), "Active refund policies");
            Record(blockers, await SettingsUsageBatch.ReadAsync(requests
                .Where(x => x.Status == ShikshaMitra.Finance.Fees.FeeRefund.FeeRefundStatus.Approved && !x.Settlements.Any())
                .Select(x => (Guid?)x.PayingBankAccountId), activeIds, AsyncExecuter), "Approved refunds awaiting settlement");
        }
        var headIds = rows.Where(x => x.AccountHeadId.HasValue).Select(x => x.AccountHeadId!.Value).Distinct().ToArray();
        var heads = await AsyncExecuter.ToListAsync((await accountHeadRepository.GetQueryableAsync()).Where(x => Enumerable.Contains(headIds, x.Id)).Select(x => new { x.Id, x.Name }));
        var names = heads.ToDictionary(x => x.Id, x => x.Name);
        return rows.Select(row =>
        {
            var areas = usage.GetValueOrDefault(row.Id) ?? [];
            var response = Map(row, false, row.AccountHeadId.HasValue ? names.GetValueOrDefault(row.AccountHeadId.Value) : null, areas.Count > 0);
            response.UsageAreas = areas;
            response.DeactivationBlockers = blockers.GetValueOrDefault(row.Id) ?? [];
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
