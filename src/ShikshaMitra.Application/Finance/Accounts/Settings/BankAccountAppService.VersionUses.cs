using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Settings.Dtos;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Audit;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Accounts.Settings;

public partial class BankAccountAppService
{
	private sealed record BankLabelUse(Guid Id, string ConcurrencyStamp, TransactionType Type);

	private sealed record BankLabelPlan(string AccountSuffix, List<BankLabelUse> Uses, string? Token);

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.Edit)]
	public async Task<BankAccountVersionImpactResponse> GetVersionImpactAsync(Guid id, string bankName)
	{
		var bank = await bankAccountRepository.GetAsync(id);
		await EnsureScopeAsync(bank.AcademicYearId);
		var plan = await BuildBankLabelUsePlanAsync(bank, bankName);
		return new BankAccountVersionImpactResponse
		{
			UpdatableIncomeCount = plan.Uses.Count(row => row.Type == TransactionType.Income),
			UpdatableExpenseCount = plan.Uses.Count(row => row.Type == TransactionType.Expense),
			ExistingUsesToken = plan.Token
		};
	}

	private async Task<BankLabelPlan> BuildBankLabelUsePlanAsync(BankAccount bank, string proposedName)
	{
		var name = proposedName?.Trim();
		if (string.IsNullOrEmpty(name) || name.Length > AccountSettingConsts.MaxBankNameLength ||
			string.Equals(name, bank.BankName, StringComparison.Ordinal) || bank.AccountNumber.Length < 4)
			return new("", [], null);
		var suffix = bank.AccountNumber[^4..];
		if (!suffix.All(char.IsAsciiDigit)) return new("", [], null);
		var income = await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Accounts_IncomeTracking.View) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Accounts_IncomeTracking.Add);
		var expense = await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Accounts_ExpenseTracking.View) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Finance.Accounts_ExpenseTracking.Add);
		if (!income && !expense) return new("", [], null);
		var mask = $" • {suffix}";
		var newLabel = name + mask;
		var transactionRows = AccountsRecognitionQuery.ExcludeNone(await transactions.GetQueryableAsync(),
			await LazyServiceProvider.LazyGetRequiredService<IRepository<TransactionCategory, Guid>>().GetQueryableAsync());
		var uses = await AsyncExecuter.ToListAsync(transactionRows.Where(row =>
			row.TenantId == bank.TenantId && row.AcademicYearId == bank.AcademicYearId && row.BankAccountId == bank.Id &&
			row.IsConfirmed && row.PaymentMethod != 0 && row.CashCollectionId == null && row.SourceKey == null && row.SourceId == null &&
			row.StudentId == null && row.EmployeeId == null && row.FinanceFeeAccountId == null &&
			(income && row.TransactionType == TransactionType.Income || expense && row.TransactionType == TransactionType.Expense) &&
			row.BankLabelSnapshot != null && row.BankLabelSnapshot.Length > mask.Length &&
			row.BankLabelSnapshot.EndsWith(mask) && (row.BankDisplayLabel ?? row.BankLabelSnapshot) != newLabel)
			.OrderBy(row => row.Id)
			.Select(row => new BankLabelUse(row.Id, row.ConcurrencyStamp, row.TransactionType)));
		var token = uses.Count == 0 ? null : Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			bank.Id, bank.ConcurrencyStamp, ProposedName = name, Uses = uses
		})));
		return new(suffix, uses, token);
	}

	private async Task<BankLabelPlan> RequireBankLabelUsePlanAsync(BankAccount bank, UpdateBankAccountRequest input)
	{
		if (string.IsNullOrWhiteSpace(input.ExistingUsesChangeReason))
			throw new UserFriendlyException("Enter a reason to update existing bank account uses.");
		var plan = await BuildBankLabelUsePlanAsync(bank, input.BankName);
		if (plan.Token == null || plan.Uses.Count != input.ExpectedExistingUseCount ||
			!string.Equals(plan.Token, input.ExistingUsesToken, StringComparison.Ordinal))
			throw BankLabelImpactChanged();
		return plan;
	}

	private async Task ApplyBankLabelUsePlanAsync(BankAccount bank, BankLabelPlan plan, string previousName,
		int previousVersion, string reason)
	{
		var pins = plan.Uses.ToDictionary(row => row.Id, row => row.ConcurrencyStamp);
		var ids = pins.Keys.ToArray();
		var rows = await transactions.GetListAsync(row => Enumerable.Contains(ids, row.Id));
		if (rows.Count != pins.Count || rows.Any(row => !string.Equals(row.ConcurrencyStamp, pins[row.Id], StringComparison.Ordinal)))
			throw BankLabelImpactChanged();
		foreach (var row in rows)
			row.RefreshBankDisplayLabel(bank.Id, bank.BankName, plan.AccountSuffix);
		await transactions.UpdateManyAsync(rows, autoSave: false);
		await LazyServiceProvider.LazyGetRequiredService<FinanceAuditWriter>().WriteAsync(bank.AcademicYearId,
			FinanceAuditEntityTypes.BankAccount, bank.Id, bank.BankName, FinanceAuditActions.Update,
			"Created a new bank account version and refreshed eligible register labels.", reason: reason,
			context: new
			{
				PreviousName = previousName, BankName = bank.BankName, PreviousVersion = previousVersion,
				NewVersion = bank.Version, UpdatedRegisterEntryIds = ids
			});
	}

	private static AbpDbConcurrencyException BankLabelImpactChanged() =>
		new("Bank account usage changed. Reload the usage review before saving.");
}
