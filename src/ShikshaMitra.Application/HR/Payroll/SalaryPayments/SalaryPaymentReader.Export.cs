using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

public partial class SalaryPaymentReader
{
	private const string CaptureKey = "HR.SalaryPayments.MaskedExport";

	// Only a serializable report transaction can reuse the matching IDs. Every page
	// still checks view access and joins to the currently authorized staff query.
	internal static void PrepareExport(IUnitOfWorkManager manager, int limit)
	{
		if (manager.Current is { Options.IsTransactional: true, Options.IsolationLevel: IsolationLevel.Serializable } unit)
			unit.Items.TryAdd(CaptureKey, new ExportCapture(limit));
	}

	private ExportCapture? CurrentExport(string month, SalaryPaymentQueryDto input)
	{
		if (units.Current is not { Options.IsTransactional: true, Options.IsolationLevel: IsolationLevel.Serializable } unit ||
			!unit.Items.TryGetValue(CaptureKey, out var value) || value is not ExportCapture capture)
			return null;
		var identity = JsonSerializer.Serialize(new
		{
			School = tenant.Id, Actor = user.Id, Month = month, input.Status, input.Search, input.Filters, input.Sorting
		});
		if (capture.Identity != identity)
		{
			capture = new ExportCapture(capture.Limit) { Identity = identity };
			unit.Items[CaptureKey] = capture;
		}
		return capture;
	}

	private sealed class ExportCapture(int limit)
	{
		public int Limit { get; } = limit;
		public string? Identity { get; init; }
		public List<Guid>? Ids { get; set; }
		public SalaryPaymentSummaryDto? Summary { get; set; }
		public List<Guid> Slice(SalaryPaymentQueryDto input) => Ids!.Skip(input.SkipCount).Take(input.MaxResultCount).ToList();
	}
}
