using System;
using System.Collections.Generic;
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
        var totals = await queries.FirstOrDefaultAsync(await TotalsAsync(bank, now));
        return Summary(bank, totals?.Incoming ?? 0, totals?.Outgoing ?? 0);
    }

    /// <summary>Combine bounded sets of per-bank aggregates in one round trip, without materializing movements.</summary>
    internal async Task<IReadOnlyDictionary<Guid, BankBalanceSummary>> ReadManyAsync(
        IReadOnlyCollection<BankAccount> banks, DateTimeOffset now)
    {
        var balances = banks.ToDictionary(x => x.Id, x => Summary(x, 0, 0));
        foreach (var group in banks.Where(x => x.OpeningBalance.HasValue).Chunk(8))
        {
            IQueryable<Movement>? batch = null;
            foreach (var bank in group)
            {
                var id = bank.Id;
                var movements = (await TotalsAsync(bank, now))
                    .Select(x => new Movement { Id = id, Credits = x.Incoming, Debits = x.Outgoing });
                batch = batch == null ? movements : batch.Concat(movements);
            }
            foreach (var movement in await queries.ToListAsync(batch!))
                balances[movement.Id] = Summary(group.Single(x => x.Id == movement.Id), movement.Credits, movement.Debits);
        }
        return balances;
    }

    private sealed class Movement
    {
        public Guid Id { get; init; }
        public decimal Credits { get; init; }
        public decimal Debits { get; init; }
    }

    private async Task<IQueryable<BankActivitySummary>> TotalsAsync(BankAccount bank, DateTimeOffset now)
    {
        var facts = await activity.QueryConstituentMovementsAsync(bank.TenantId, bank.AcademicYearId, bank.Id);
        // Constituent movements are counted once, independently of the table's filters and paging.
        return BankActivityQueryRules.Aggregates(facts.Where(x =>
            x.Panel == "activity" && (!x.BatchId.HasValue || x.CashSourceId.HasValue) && x.OccurredAt <= now));
    }

    private static BankBalanceSummary Summary(BankAccount bank, decimal credits, decimal debits) =>
        new(bank.OpeningBalance, credits, debits, bank.OpeningBalance is decimal opening
            ? CalculateAvailableBalance(opening, credits, debits) : null);

    public static decimal CalculateAvailableBalance(decimal openingBalance, decimal credits, decimal debits)
        => openingBalance + credits - debits;
}
