using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.Linq;
using Volo.Abp.Uow;
using static ShikshaMitra.HR.Payroll.SalaryPayments.SalaryPaymentReader;
using static ShikshaMitra.HR.Payroll.SalaryPayments.SalaryPaymentFilters;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

internal sealed class SalaryPaymentPageReader(SalaryPaymentReader details, ISalaryPaymentStateQuery states,
	IAsyncQueryableExecuter query, IUnitOfWorkManager units, Guid? school, Guid? actor)
{
	internal sealed record Page(List<Payslip> Rows, int Total, SalaryPaymentSummaryDto Summary);

	internal async Task<Page> ReadAsync(string month, SalaryPaymentQueryDto input, SalaryPaymentSelectionInput? selection = null)
	{
		// The queued table export already holds a serializable snapshot across every page.
		if (units.Current?.Options.IsolationLevel is IsolationLevel.Serializable or IsolationLevel.RepeatableRead)
			return await ReadSnapshotAsync(month, input, selection);
		using var read = units.Begin(new AbpUnitOfWorkOptions
			{ IsTransactional = true, IsolationLevel = IsolationLevel.RepeatableRead }, requiresNew: true);
		var page = await ReadSnapshotAsync(month, input, selection);
		await read.CompleteAsync();
		return page;
	}

	private async Task<Page> ReadSnapshotAsync(string month, SalaryPaymentQueryDto input, SalaryPaymentSelectionInput? selection)
	{
		var (sort, descending) = Validate(input);
		var issued = await details.EligibleAsync(month);
		var masked = RequiresMask(sort) || input.Filters.Any(x => RequiresMask(x.Column));
		var capture = selection == null && masked
			? SalaryPaymentExportCapture.Current(units.Current, school, actor, month, input) : null;
		if (capture?.Ids != null)
			return await HydrateAsync(issued, capture.Slice(input), capture.Ids.Count, capture.Summary!);
		var exceptions = await states.QueryAsync(month);
		var index = from row in issued
			join item in exceptions on row.Slip.Id equals item.SlipId into matches
			from item in matches.DefaultIfEmpty()
			select new SalaryPaymentIndexRow
			{
				Id = row.Document.Id, SlipId = row.Slip.Id, EmployeeId = row.Document.EmployeeId,
				Name = row.Name, Searchable = (row.Name + " " + (row.Code ?? "")).Trim(),
				NetPay = row.Slip.NetSalary, PaidAt = item.ConfirmedAt ?? row.Slip.PaidAt,
				Status = item.Kind != null && item.Resolution == null ? "review" :
					row.Slip.Status == SalarySlipStatus.Paid ? "paid" : "unpaid",
				Review = item.Resolution == "CONFIRMED" ? SalaryPaymentLabels.Confirmed :
					item.Resolution == "UNPAID" ? SalaryPaymentLabels.Unpaid :
					item.Kind == "RETURNED" ? SalaryPaymentLabels.Returned :
					item.Kind == "INCORRECT" ? SalaryPaymentLabels.Incorrect :
					item.Kind == "UNKNOWN" ? SalaryPaymentLabels.Unknown : SalaryPaymentLabels.None,
				ConfirmationId = item.ConfirmationId, ProtectedReference = item.ProtectedReference, Reference = row.Slip.PaymentReference
			};

		var summary = selection == null ? await SummarizeAsync(index) : new SalaryPaymentSummaryDto(0, 0, 0, 0, 0, 0);
		var matching = input.Status == "all" ? index : index.Where(x => x.Status == input.Status);
		if (selection?.DocumentIds is { } selected)
		{
			if (selected.Count is 0 or > SalaryPaymentLimits.MaxSelection || selected.Contains(Guid.Empty) ||
				selected.Distinct().Count() != selected.Count) throw InvalidQuery();
			matching = matching.Where(x => selected.Contains(x.Id));
		}
		var search = input.Search?.Trim().ToLowerInvariant();
		if (!string.IsNullOrEmpty(search)) matching = matching.Where(x => x.Searchable.ToLower().Contains(search));
		foreach (var group in input.Filters.Where(x => !RequiresMask(x.Column)).GroupBy(x => x.Column))
			matching = matching.Where(AnyOf(group));
		var ordered = Order(matching, sort, descending);
		List<Guid> ids;
		int total;
		var size = selection == null ? input.MaxResultCount : SalaryPaymentLimits.MaxSelection;
		if (masked)
		{
			(ids, total) = await details.Masked.ReadAsync(ordered, input, sort, descending,
				capture == null ? input.SkipCount : 0, capture?.Limit ?? size);
			if (capture != null)
			{
				if (total > capture.Limit) throw new Volo.Abp.BusinessException(HRErrorCodes.ReportPopulationTooLarge);
				capture.Ids = ids;
				capture.Summary = summary;
				ids = capture.Slice(input);
			}
		}
		else
		{
			total = selection != null || !string.IsNullOrEmpty(search) || input.Filters.Count > 0
				? await query.CountAsync(matching)
				: input.Status switch
				{
					"unpaid" => summary.Unpaid, "paid" => summary.Paid, "review" => summary.Review,
					_ => summary.Unpaid + summary.Paid + summary.Review
				};
			ids = input.SkipCount >= total || (selection != null && total > size) ? [] :
				await query.ToListAsync(ordered.Skip(input.SkipCount).Take(size).Select(x => x.Id));
		}
		if (selection != null && total > size) return new([], total, summary);
		return await HydrateAsync(issued, ids, total, summary);
	}

	private async Task<Page> HydrateAsync(IQueryable<Issued> issued, List<Guid> ids, int total, SalaryPaymentSummaryDto summary)
	{
		if (ids.Count == 0) return new([], total, summary);
		var rows = (await details.ReadDetailsAsync(issued.Where(x => ids.Contains(x.Document.Id)))).ToDictionary(x => x.DocumentId);
		if (rows.Count != ids.Count) throw new Volo.Abp.BusinessException(HRErrorCodes.SalaryBankSheetChanged);
		return new(ids.Select(id => rows[id]).ToList(), total, summary);
	}

	private async Task<SalaryPaymentSummaryDto> SummarizeAsync(IQueryable<SalaryPaymentIndexRow> rows)
	{
		var totals = (await query.ToListAsync(rows.GroupBy(x => x.Status)
			.Select(x => new { Status = x.Key, Count = x.Count(), Amount = x.Sum(item => item.NetPay) })))
			.ToDictionary(x => x.Status);
		var unpaid = totals.GetValueOrDefault("unpaid");
		var paid = totals.GetValueOrDefault("paid");
		var review = totals.GetValueOrDefault("review");
		return new(unpaid?.Count ?? 0, paid?.Count ?? 0, review?.Count ?? 0,
			unpaid?.Amount ?? 0, paid?.Amount ?? 0, review?.Amount ?? 0);
	}

	private static IOrderedQueryable<SalaryPaymentIndexRow> Order(IQueryable<SalaryPaymentIndexRow> rows, string sort, bool descending)
	{
		var ordered = sort switch
		{
			"netPay" => descending ? rows.OrderByDescending(x => x.NetPay) : rows.OrderBy(x => x.NetPay),
			"paidAt" => descending ? rows.OrderByDescending(x => x.PaidAt) : rows.OrderBy(x => x.PaidAt),
			"paymentException" => descending ? rows.OrderByDescending(x => x.Review) : rows.OrderBy(x => x.Review),
			_ => descending && sort == "employeeName" ? rows.OrderByDescending(x => x.Name) : rows.OrderBy(x => x.Name)
		};
		return ordered.ThenBy(x => x.Id);
	}
}

internal sealed class SalaryPaymentIndexRow
{
	public Guid Id { get; init; }
	public Guid SlipId { get; init; }
	public Guid EmployeeId { get; init; }
	public required string Name { get; init; }
	public required string Searchable { get; init; }
	public required string Status { get; init; }
	public required string Review { get; init; }
	public decimal NetPay { get; init; }
	public DateTimeOffset? PaidAt { get; init; }
	public Guid? ConfirmationId { get; init; }
	public string? ProtectedReference { get; init; }
	public string? Reference { get; init; }
}
