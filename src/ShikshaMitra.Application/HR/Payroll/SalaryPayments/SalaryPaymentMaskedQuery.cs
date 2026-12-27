using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using static ShikshaMitra.HR.Payroll.SalaryPayments.SalaryPaymentReader;
using static ShikshaMitra.HR.Payroll.SalaryPayments.SalaryPaymentFilters;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

internal sealed class SalaryPaymentMaskedQuery(IEmployeePayrollDetailsRepository bankDetails,
	IRepository<PayslipCorrection, Guid> corrections, ISalaryPaymentProtection protection,
	ICurrentTenant tenant, ICancellationTokenProvider cancellation)
{
	// The bank destination and replacement reference are encrypted. Only an explicit
	// filter or sort on a derived display value reads these candidates, one at a time.
	// Keep IDs and masked sort keys only, bounded by the requested window.
	internal async Task<(List<Guid> Ids, int Total)> ReadAsync(IOrderedQueryable<SalaryPaymentIndexRow> rows,
		SalaryPaymentQueryDto input, string sort, bool descending, int skip, int size)
	{
		var filters = input.Filters.Where(x => RequiresMask(x.Column)).ToLookup(x => x.Column);
		var derivedSort = RequiresMask(sort);
		var limit = (long)skip + size;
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
			var pending = Pending(await corrections.GetQueryableAsync());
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
			while (retained.Count > skip) ids.Add(retained.Dequeue());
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
			else if (total >= skip && ids.Count < size) ids.Add(id);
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
