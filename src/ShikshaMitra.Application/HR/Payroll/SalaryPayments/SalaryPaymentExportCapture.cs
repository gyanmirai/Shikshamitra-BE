using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

internal sealed class SalaryPaymentExportCapture(int limit)
{
	private const string CaptureKey = "HR.SalaryPayments.MaskedExport";
	internal int Limit { get; } = limit;
	private string? Identity { get; init; }
	internal List<Guid>? Ids { get; set; }
	internal SalaryPaymentSummaryDto? Summary { get; set; }
	internal List<Guid> Slice(SalaryPaymentQueryDto input) => Ids!.Skip(input.SkipCount).Take(input.MaxResultCount).ToList();

	// Only a serializable report transaction can reuse the matching IDs. Every page
	// still checks view access and joins to the currently authorized staff query.
	internal static void PrepareExport(IUnitOfWorkManager manager, int limit)
	{
		if (manager.Current is { Options.IsTransactional: true, Options.IsolationLevel: IsolationLevel.Serializable } unit)
			unit.Items.TryAdd(CaptureKey, new SalaryPaymentExportCapture(limit));
	}

	internal static SalaryPaymentExportCapture? Current(IUnitOfWork? unit, Guid? school, Guid? actor, string month,
		SalaryPaymentQueryDto input)
	{
		if (unit is not { Options.IsTransactional: true, Options.IsolationLevel: IsolationLevel.Serializable } ||
			!unit.Items.TryGetValue(CaptureKey, out var value) || value is not SalaryPaymentExportCapture capture)
			return null;
		var identity = JsonSerializer.Serialize(new
		{
			School = school, Actor = actor, Month = month, input.Status, input.Search, input.Filters, input.Sorting
		});
		if (capture.Identity != identity)
		{
			capture = new SalaryPaymentExportCapture(capture.Limit) { Identity = identity };
			unit.Items[CaptureKey] = capture;
		}
		return capture;
	}
}
