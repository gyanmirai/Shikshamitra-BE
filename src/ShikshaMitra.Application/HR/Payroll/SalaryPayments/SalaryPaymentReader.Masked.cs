using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.SalarySlips;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

public partial class SalaryPaymentReader
{
	private static bool RequiresMask(string column) => column is "maskedAccountNumber" or "sheetIssue" or "paymentReference";

	// The bank destination and replacement reference are encrypted. Only an explicit
	// filter or sort on a derived display value reads these candidates, one at a time.
	// Keep IDs and masked sort keys only, bounded by the requested window.
	private async Task<(List<Guid> Ids, int Total)> MaskedPageAsync(IOrderedQueryable<IndexRow> rows,
		SalaryPaymentQueryDto input, string sort, bool descending, int size)
	{
		var filters = input.Filters.Where(x => RequiresMask(x.Column)).ToLookup(x => x.Column);
		var derivedSort = RequiresMask(sort);
		var limit = (long)input.SkipCount + size;
		var retained = new PriorityQueue<Guid, (string Value, Guid Id)>(Comparer<(string Value, Guid Id)>.Create((a, b) =>
		{
			var order = descending ? StringComparer.OrdinalIgnoreCase.Compare(a.Value, b.Value) :
				StringComparer.OrdinalIgnoreCase.Compare(b.Value, a.Value);
			return order != 0 ? order : b.Id.CompareTo(a.Id);
		}));
		var ids = new List<Guid>();
		var total = 0;
		if (input.Status == "unpaid")
		{
			var includeIssue = filters.Contains("sheetIssue") || sort == "sheetIssue";
			var pending = (await corrections.GetQueryableAsync()).Where(x =>
				x.Status == "DRAFT" || x.Status == "CALCULATED" || x.Status == "REVIEWED");
			var values = from row in rows
				join account in await bankDetails.GetQueryableAsync() on row.EmployeeId equals account.EmployeeId into accounts
				from account in accounts.DefaultIfEmpty()
				select new
				{
					row.Id, row.NetPay, account.BankName, account.AccountNumber, account.IfscCode,
					Holder = includeIssue ? account.AccountHolderName : null,
					Correcting = includeIssue && pending.Any(c => c.SalarySlipId == row.SlipId)
				};
			await foreach (var item in Stream(values).WithCancellation(cancellation.Token))
			{
				var bank = new BankAccount(Clean(item.BankName), null, Clean(item.Holder), Clean(item.AccountNumber),
					Clean(item.IfscCode)?.ToUpperInvariant());
				var account = SalaryPaymentLabels.Account(bank.BankName, SalarySlipProjectionFormatting.MaskAccountNumber(bank.Number), bank.Ifsc);
				var sheet = includeIssue ? SalaryPaymentLabels.Sheet(FindSheetIssue(item.NetPay, item.Correcting, bank)) : "";
				if (Matches("maskedAccountNumber", account) && Matches("sheetIssue", sheet))
					Collect(item.Id, sort == "sheetIssue" ? sheet : account);
			}
		}
		else
		{
			var values = rows.Select(x => new { x.Id, x.ConfirmationId, x.ProtectedReference, x.Reference });
			await foreach (var item in Stream(values).WithCancellation(cancellation.Token))
			{
				var reference = item.ConfirmationId is { } confirmation && item.ProtectedReference != null
					? protection.Read(tenant.Id!.Value, confirmation, "Reference", item.ProtectedReference) : item.Reference;
				var display = SalaryPaymentException.MaskReference(reference) ?? "-";
				if (Matches("paymentReference", display)) Collect(item.Id, display);
			}
		}
		if (derivedSort)
		{
			while (retained.Count > input.SkipCount) ids.Add(retained.Dequeue());
			ids.Reverse();
		}
		return (ids, total);

		void Collect(Guid id, string display)
		{
			if (derivedSort)
			{
				if (retained.Count < limit) retained.Enqueue(id, (display, id));
				else retained.EnqueueDequeue(id, (display, id));
			}
			else if (total >= input.SkipCount && ids.Count < size) ids.Add(id);
			total++;
		}

		bool Matches(string column, string display) => !filters.Contains(column) || filters[column].Any(filter => filter.Type switch
		{
			"equals" => display.Equals(filter.Value, StringComparison.OrdinalIgnoreCase),
			"startsWith" => display.StartsWith(filter.Value, StringComparison.OrdinalIgnoreCase),
			"endsWith" => display.EndsWith(filter.Value, StringComparison.OrdinalIgnoreCase),
			_ => display.Contains(filter.Value, StringComparison.OrdinalIgnoreCase)
		});

		static IAsyncEnumerable<T> Stream<T>(IQueryable<T> source) => (IAsyncEnumerable<T>)source;
	}
}
