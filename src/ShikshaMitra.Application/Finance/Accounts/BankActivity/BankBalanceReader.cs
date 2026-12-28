using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;

namespace ShikshaMitra.Finance.Accounts.BankActivity;

public class BankBalanceReader(IBankActivityQuerySource activity, IAsyncQueryableExecuter queries) : ITransientDependency
{
    public async Task<BankBalanceSummary> ReadAsync(BankAccount bank, DateTimeOffset now)
    {
        if (!bank.OpeningBalance.HasValue) return new(null, 0, 0, null);
        var facts = await activity.QueryAsync(bank.TenantId, bank.AcademicYearId, bank.Id);
        // Constituent movements are counted once, independently of the table's filters and paging.
        var totals = await queries.FirstOrDefaultAsync(BankActivityQueryRules.Aggregates(facts.Where(x =>
            x.Panel == "activity" && (!x.BatchId.HasValue || x.CashSourceId.HasValue) && x.OccurredAt <= now)));
        var credits = totals?.Incoming ?? 0;
        var debits = totals?.Outgoing ?? 0;
        return new(bank.OpeningBalance, credits, debits, CalculateAvailableBalance(bank.OpeningBalance.Value, credits, debits));
    }

    public static decimal CalculateAvailableBalance(decimal openingBalance, decimal credits, decimal debits)
        => openingBalance + credits - debits;
}
