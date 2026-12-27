using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using ShikshaMitra.HR.Payroll.SalarySlips;

namespace ShikshaMitra.HR.Reports;

public partial class HrTableExportSources
{
	private async Task EnsurePaymentAccessAsync(HrTableExportRequest request)
	{
		// Polling, cancellation and download must not reprocess encrypted bank candidates.
		await Service<IAuthorizationService>().CheckAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.View);
		await Service<SalarySlipAccessService>().GetIssuedHistoryEmployeesAsync();
		var (_, input) = PaymentQuery(request, BuildPageQuery(request, 0, 1), 0, 1);
		SalaryPaymentFilters.ValidateExport(input);
	}

	private static (string Month, SalaryPaymentQueryDto Input) PaymentQuery(
		HrTableExportRequest request, JsonObject query, int offset, int size)
	{
		var month = query["monthYear"]?.ToString();
		var status = query["status"]?.ToString();
		var search = query["search"]?.ToString()?.Trim();
		var criteria = ReportingCriteria(request);
		if (string.IsNullOrEmpty(month) || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
			CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
			status is not ("unpaid" or "paid" or "review") ||
			criteria.Sorts is null or { Count: > 1 } || criteria.Filters == null || criteria.Filters.Any(f => f == null) ||
			criteria.Sorts.Any(sort => sort == null || sort.Direction is not ("asc" or "desc")) ||
			!string.IsNullOrWhiteSpace(criteria.Search) && !string.IsNullOrEmpty(search) && criteria.Search.Trim() != search)
			throw HrReportingEngine.Invalid("Provide one valid salary payment month, status and set of filters.");
		if (request.Columns.Any(x => status == "unpaid" ? x.Id is "paidAt" or "paymentReference" :
			x.Id is "sheetIssue" or "maskedAccountNumber"))
			throw HrReportingEngine.Invalid("Select columns from the current salary payment tab.");
		var input = new SalaryPaymentQueryDto
		{
			Status = status, Search = search ?? criteria.Search, SkipCount = offset, MaxResultCount = size,
			Sorting = criteria.Sorts.FirstOrDefault() is { } sort ? $"{sort.Column} {sort.Direction}" : null,
			Filters = criteria.Filters.Select(PaymentFilter).ToList()
		};
		return (month, input);
	}

	private async Task<object> ReadPaymentsAsync(HrTableExportRequest request, JsonObject query, int offset, int size)
	{
		var (month, input) = PaymentQuery(request, query, offset, size);
		SalaryPaymentExportCapture.PrepareExport(Service<Volo.Abp.Uow.IUnitOfWorkManager>(), HrReportingEngine.MaximumPopulation);
		var page = await Service<ISalaryPaymentAppService>().GetMonthAsync(month, input);
		// No bank verification tokens, exception notes, unmasked references or destination numbers enter the report.
		return new
		{
			page.TotalCount,
			Items = page.Items.Select(x => new
			{
				x.EmployeeId, EmployeeName = (x.EmployeeName + " " + x.EmployeeCode).Trim(),
				x.NetPay, x.PaidAt, x.PaymentReference,
				MaskedAccountNumber = input.Status == "unpaid" ? SalaryPaymentLabels.Account(x.BankName, x.MaskedAccountNumber, x.IfscCode) : null,
				SheetIssue = input.Status == "unpaid" ? SalaryPaymentLabels.Sheet(x.SheetIssue) : null,
				PaymentException = SalaryPaymentLabels.Review(x.PaymentException)
			}).ToList()
		};
	}

	private static SalaryPaymentFilter PaymentFilter(HrReportTableFilterDto filter)
	{
		var value = filter.Value;
		if (filter.Type == "between" && value.ValueKind == JsonValueKind.Object &&
			value.TryGetProperty("min", out var min) && value.TryGetProperty("max", out var max))
			return new() { Column = filter.Column, Type = filter.Type, Value = min.ToString(), Maximum = max.ToString() };
		if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
			throw HrReportingEngine.Invalid("Provide a valid salary payment filter value.");
		return new() { Column = filter.Column, Type = filter.Type, Value = value.ToString() };
	}
}
