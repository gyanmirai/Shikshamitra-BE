using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Accounts.Activity;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Settings.Dtos;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.Audit;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Finance.Settings;

public partial class SettingsTableFilters_Tests
{
    [Fact]
    public async Task Bank_account_version_choices_preserve_evidence_and_refresh_only_eligible_register_labels()
    {
        using var tenant = GetRequiredService<ICurrentTenant>().Change(Guid.NewGuid());
        using var identityScope = BeginPrincipal();
        var year = await YearAsync();
        var bankId = await SeedAsync("bank", year, "Original Bank", 1);
        var categoryId = await SeedAsync("income", year, "Training", 1);
        var date = new DateTime(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);
        const string originalLabel = "Original Bank • 1001";
        var manual = new Transaction(Guid.NewGuid(), TenantId, year, categoryId, "Manual entry", [],
            750m, 3, date, null, TransactionType.Income);
        manual.SetManualRouting("Training", bankId, originalLabel, "MANUAL");
        await InsertAsync(manual);
        var automatic = Transaction.Automatic(Guid.NewGuid(), TenantId, year, categoryId, "Training",
            bankId, originalLabel, "Collection entry", 550m, 3, date, TransactionType.Income,
            $"collection:{Guid.NewGuid()}", Guid.NewGuid(), null);
        await InsertAsync(automatic);
        var banks = GetRequiredService<IBankAccountAppService>();
        var bank = await banks.GetAsync(bankId);

        UpdateBankAccountRequest Change(BankAccountResponse current, string bankName) => new()
        {
            BankName = bankName, BranchName = current.BranchName, BranchAddress = current.BranchAddress,
            AccountHolderName = current.AccountHolderName, AccountType = current.AccountType, Purpose = current.Purpose,
            AccountNumber = current.AccountNumber!, IfscCode = current.IfscCode, UpiId = current.UpiId,
            ConcurrencyStamp = current.ConcurrencyStamp
        };

        var future = await banks.UpdateAsync(bankId, Change(bank, "Future Bank"));
        future.Id.ShouldBe(bank.Id);
        future.Version.ShouldBe(bank.Version + 1);
        var register = GetRequiredService<IAccountsActivityAppService>();
        var registerInput = new AccountsActivityInput { AcademicYearId = year, Direction = "income", Source = "income" };
        (await register.GetListAsync(registerInput)).Items.Single(row => row.Id == manual.Id).BankLabel.ShouldBe(originalLabel);

        const string newName = "Updated Bank";
        var impact = await banks.GetVersionImpactAsync(bankId, newName);
        impact.UpdatableUseCount.ShouldBe(1);
        impact.ExistingUsesToken.ShouldNotBeNull();
        var adopt = Change(future, newName);
        adopt.UpdateExistingUses = true;
        adopt.ExistingUsesChangeReason = "Update names shown in the register";
        adopt.ExpectedExistingUseCount = 1;
        adopt.ExistingUsesToken = "stale";
        await Should.ThrowAsync<AbpDbConcurrencyException>(() => banks.UpdateAsync(bankId, adopt));
        (await banks.GetAsync(bankId)).Version.ShouldBe(future.Version);

        adopt.ExistingUsesToken = impact.ExistingUsesToken;
        var updated = await banks.UpdateAsync(bankId, adopt);
        updated.Id.ShouldBe(bankId);
        updated.Version.ShouldBe(future.Version + 1);
        updated.MaskedAccountNumber.ShouldBe(bank.MaskedAccountNumber);
        updated.MaskedUpiId.ShouldBe(bank.MaskedUpiId);
        registerInput.Filters = """[{"column":"bankLabel","type":"equals","value":"Updated Bank • 1001"}]""";
        (await register.GetListAsync(registerInput)).Items.Single().Id.ShouldBe(manual.Id);
        (await register.GetDetailAsync(year, "income", manual.Id)).BankLabel.ShouldBe("Updated Bank • 1001");
        var transactions = GetRequiredService<IRepository<Transaction, Guid>>();
        var retained = await transactions.GetAsync(manual.Id);
        retained.BankLabelSnapshot.ShouldBe(originalLabel);
        retained.BankAccountId.ShouldBe(bank.Id);
        retained.Amount.ShouldBe(750m);
        (await transactions.GetAsync(automatic.Id)).BankDisplayLabel.ShouldBeNull();
        var audit = (await GetRequiredService<IRepository<FinanceAuditEvent, Guid>>()
            .GetListAsync(row => row.EntityId == bankId && row.Reason != null)).Single();
        audit.Reason.ShouldBe(adopt.ExistingUsesChangeReason);
        audit.ContextJson.ShouldNotBeNull().ShouldNotContain(bank.AccountNumber!);
        audit.ContextJson.ShouldNotContain(bank.IfscCode);
        audit.ContextJson.ShouldNotContain(bank.UpiId!);
    }
}
