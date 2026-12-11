using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Accounts.Incomes;

namespace ShikshaMitra.Finance.Accounts.CashManagement;

public sealed partial class CashReadQueries
{
	public async Task<(IReadOnlyList<CashExpenseFact> Items, int TotalCount)> ReadExpensesAsync(
		IQueryable<CashCollection> sources, IQueryable<Transaction>? unlinkedCashRefunds,
		DateTimeOffset? start, DateTimeOffset? end, int skip, int take)
	{
		var db = await contexts.GetDbContextAsync();
		if (!db.Database.IsNpgsql())
			return await ReadSqliteExpensesAsync(sources, unlinkedCashRefunds, start, end, skip, take);

		var rows = ExpenseRowsQuery(db, sources, unlinkedCashRefunds, start, end);
		var count = await rows.CountAsync();
		var page = await rows.OrderByDescending(x => x.PaymentDate).ThenBy(x => x.Id).Skip(skip).Take(take).ToListAsync();
		return (page.Select(x => new CashExpenseFact(x.Id, x.Name, x.Amount, x.PaymentDate,
			x.SourceReferences == null ? null : string.Join(", ", x.SourceReferences))).ToList(), count);
	}

	internal static IQueryable<CashExpenseReadRow> ExpenseRowsQuery(ShikshaMitraDbContext db,
		IQueryable<CashCollection> sources, IQueryable<Transaction>? unlinkedCashRefunds,
		DateTimeOffset? start, DateTimeOffset? end)
	{
		// The link is stored on the owning receipt. Older single-source expenses use their allocation ID.
		var links = db.Database.SqlQuery<CashExpenseLink>($$"""
			SELECT expense."Id" AS "AllocationId", COALESCE(
				CASE WHEN evidence.link_id ~ '^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$'
					THEN evidence.link_id::uuid END, expense."Id") AS "TransactionId"
			FROM "Finance_CashExpenses" expense
			JOIN "Finance_CashCollections" cash ON expense."CashCollectionId" = cash."Id"
			CROSS JOIN LATERAL (SELECT cash."ExtraProperties"::jsonb ->>
				('ExpenseTransaction:' || replace(expense."Id"::text, '-', '')) AS link_id) evidence
			""");
		var allocations = sources.SelectMany(cash => cash.Expenses, (cash, expense) =>
			new { expense.Id, expense.Name, expense.Amount, expense.PaymentDate, cash.Reference });
		if (start.HasValue && end.HasValue)
			allocations = allocations.Where(x => x.PaymentDate >= start.Value && x.PaymentDate < end.Value);
		var rows = from allocation in allocations
		           join link in links on allocation.Id equals link.AllocationId
		           group allocation by link.TransactionId into payment
		           select new CashExpenseReadRow
		           {
			           Id = payment.Key,
			           Name = payment.Min(x => x.Name)!,
			           Amount = payment.Sum(x => x.Amount),
			           PaymentDate = payment.Max(x => x.PaymentDate),
			           SourceReferences = EF.Functions.ArrayAgg(payment.Select(x => x.Reference).Distinct().OrderBy(x => x))
		           };
		if (unlinkedCashRefunds == null) return rows;

		// Normalize the register's legacy UTC timestamp mapping to the allocation date type for the union.
		var dateType = db.Model.FindEntityType(typeof(Transaction))!.FindProperty(nameof(Transaction.PaymentDate))!.GetColumnType();
		var refundDates = dateType == "timestamp without time zone"
			? db.Database.SqlQuery<CashRefundDate>($"""
				SELECT "Id", "PaymentDate" AT TIME ZONE 'UTC' AS "PaymentDate" FROM "Finance_Transactions"
				""")
			: db.Database.SqlQuery<CashRefundDate>($"""
				SELECT "Id", "PaymentDate" FROM "Finance_Transactions"
				""");
		return rows.Concat(from refund in unlinkedCashRefunds
		                   join date in refundDates on refund.Id equals date.Id
		                   select new CashExpenseReadRow
		                   {
			                   Id = refund.Id, Name = refund.Name, Amount = refund.Amount,
			                   PaymentDate = date.PaymentDate, SourceReferences = null
		                   });
	}

	private static async Task<(IReadOnlyList<CashExpenseFact> Items, int TotalCount)> ReadSqliteExpensesAsync(
		IQueryable<CashCollection> sources, IQueryable<Transaction>? unlinkedCashRefunds,
		DateTimeOffset? start, DateTimeOffset? end, int skip, int take)
	{
		var allocations = await sources.SelectMany(cash => cash.Expenses, (cash, expense) =>
			new { expense.Id, expense.Name, expense.Amount, expense.PaymentDate, cash.Reference, cash.ExtraProperties }).ToListAsync();
		var rows = allocations.Where(x => !start.HasValue || x.PaymentDate >= start.Value && x.PaymentDate < end!.Value)
			.GroupBy(x => CashExpenseRecord.ResolveTransactionId(x.Id, x.ExtraProperties))
			.Select(group => new CashExpenseFact(group.Key, group.Min(x => x.Name)!, group.Sum(x => x.Amount),
				group.Max(x => x.PaymentDate), string.Join(", ", group.Select(x => x.Reference).Distinct().OrderBy(x => x))))
			.ToList();
		if (unlinkedCashRefunds != null)
		{
			var refunds = await unlinkedCashRefunds.Select(x => new { x.Id, x.Name, x.Amount, x.PaymentDate }).ToListAsync();
			rows.AddRange(refunds.Select(x => new CashExpenseFact(x.Id, x.Name, x.Amount,
				new DateTimeOffset(DateTime.SpecifyKind(x.PaymentDate, DateTimeKind.Utc)), null)));
		}
		return (rows.OrderByDescending(x => x.PaymentDate).ThenBy(x => x.Id).Skip(skip).Take(take).ToList(), rows.Count);
	}

	internal sealed class CashExpenseReadRow
	{
		public Guid Id { get; init; }
		public string Name { get; init; } = "";
		public decimal Amount { get; init; }
		public DateTimeOffset PaymentDate { get; init; }
		public string[]? SourceReferences { get; init; }
	}

	private sealed class CashExpenseLink
	{
		public Guid AllocationId { get; init; }
		public Guid TransactionId { get; init; }
	}

	private sealed class CashRefundDate
	{
		public Guid Id { get; init; }
		public DateTimeOffset PaymentDate { get; init; }
	}
}
