using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Finance.Accounts.CashManagement;
using ShikshaMitra.Finance.Accounts.Incomes;
using ShikshaMitra.Finance.Accounts.Transactions;
using ShikshaMitra.Finance.FeeReceiptTests;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Finance.Accounts;

[Collection(FinanceReceiptApiTestCollection.Name)]
public class CashRefundFunding_Tests(FinanceReceiptApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
    [Fact]
    public async Task Cash_refund_expense_preserves_the_recipient_when_funded_by_several_cash_sources()
    {
        var year = Factory.SeededAcademicYearId;
        var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
        var userId = Guid.Parse(TestAuthHandler.TestUserId);
        using var services = Factory.Services.CreateScope();
        var provider = services.ServiceProvider;
        using var tenant = provider.GetRequiredService<ICurrentTenant>().Change(tenantId);
        using var principal = provider.GetRequiredService<ICurrentPrincipalAccessor>().Change(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(AbpClaimTypes.UserId, userId.ToString())], "Test")));
        using var uow = provider.GetRequiredService<IUnitOfWorkManager>().Begin(isTransactional: true, requiresNew: true);
        var sources = provider.GetRequiredService<IRepository<CashCollection, Guid>>();
        var now = DateTimeOffset.UtcNow;
        var first = new CashCollection(Guid.NewGuid(), tenantId, year, Guid.NewGuid(), "test:cash-refund-1",
            null, "First cash source", "Funding payer A", 20m, now.AddYears(-9), userId, null, null);
        var second = new CashCollection(Guid.NewGuid(), tenantId, year, Guid.NewGuid(), "test:cash-refund-2",
            null, "Second cash source", "Funding payer B", 15m, now.AddYears(-8), userId, null, null);
        await sources.InsertAsync(first);
        await sources.InsertAsync(second, autoSave: true);

        var recipient = Guid.NewGuid();
        var account = Guid.NewGuid();
        var expense = Transaction.Automatic(Guid.NewGuid(), tenantId, year, Guid.NewGuid(), "Refunds", null, null,
            "Cash refund", 30.01m, 0, now.UtcDateTime, TransactionType.Expense, "refund:funding-test", Guid.NewGuid(),
            recipient, financeFeeAccountId: account);

        var allocator = provider.GetRequiredService<CashExpenseAllocator>();
        var available = await allocator.GetAvailableAsync(year, now);
        await provider.GetRequiredService<ICashCollectionLock>().AcquireAsync(year);
        await allocator.AllocateAsync(expense, now, useFundingPayer: false);
        (await allocator.GetAvailableAsync(year, now)).ShouldBe(available - 30.01m);

        expense.StudentId.ShouldBe(recipient);
        expense.FinanceFeeAccountId.ShouldBe(account);
        expense.CashCollectionId.ShouldBe(first.Id);
        first.Expenses.Single().Amount.ShouldBe(20m);
        second.Expenses.Single().Amount.ShouldBe(10.01m);
        second.RemainingAmount.ShouldBe(4.99m);
        first.ExtraProperties["ExpenseTransaction:" + first.Expenses.Single().Id.ToString("N")].ShouldBe(expense.Id.ToString());
        second.ExtraProperties["ExpenseTransaction:" + second.Expenses.Single().Id.ToString("N")].ShouldBe(expense.Id.ToString());
        expense.ExtraProperties["CashAllocations"]?.ToString().ShouldNotBeNull().ShouldContain(second.Id.ToString());
    }
}
