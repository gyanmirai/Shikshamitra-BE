using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
public class TransportReportData(TransportReportAuthority authority, TransportReportOptionsReader options,
	TransportPricingModelReader pricing, TransportOperationalReportReader operations,
	TransportFeeReportReader fees) : ApplicationService, ITransientDependency
{
	internal async Task NormalizeAsync(TransportReportRequestDto input)
	{
		var context = await authority.EnsureReadAsync(input);
		input.AcademicYearId = context.Year.Id;
		input.AcademicMediumId = Guid.Empty;
		var today = await pricing.GetSchoolDateAsync(Clock.Now.ToUniversalTime());
		TransportReportCriteria.Normalize(input, DateOnly.FromDateTime(context.Year.StartDate),
			DateOnly.FromDateTime(context.Year.EndDate), today);
		await options.ValidateLookupsAsync(input, context.FullMedium);
	}

	public async Task<TransportReportPreviewDto> ReadAsync(TransportReportRequestDto input, bool all = false)
	{
		await NormalizeAsync(input);
		var report = TransportReportCriteria.IsFeeReport(input.ReportType)
			? await fees.ReadAsync(input, all: true)
			: await operations.ReadAsync(input, all: true);
		if (!string.IsNullOrWhiteSpace(input.Sorting))
		{
			var parts = input.Sorting.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			if (parts.Length != 2 || parts[1] is not ("asc" or "desc") || !report.Columns.Any(column => column.Key == parts[0]))
				throw TransportReportCriteria.Invalid("sorting");
			var comparer = Comparer<string?>.Create(CompareValues);
			report.Rows = (parts[1] == "asc"
				? report.Rows.OrderBy(row => row.GetValueOrDefault(parts[0]), comparer)
				: report.Rows.OrderByDescending(row => row.GetValueOrDefault(parts[0]), comparer)).ToList();
		}
		report.TotalCount = report.Rows.Count;
		if (!all) report.Rows = report.Rows.Skip(input.SkipCount).Take(input.MaxResultCount).ToList();
		return report;
	}

	internal async Task EnsureSubjectsAsync(TransportReportRequestDto input, TransportReportSubjects manifest)
	{
		await authority.EnsureEmployeesAsync(manifest.EmployeeIds);
		if (TransportReportCriteria.IsFeeReport(input.ReportType))
		{
			if (input.ReportType != "PricingCoverage") await fees.EnsureSubjectsAsync(input, manifest.StudentIds, manifest.FinanceAccountIds);
			return;
		}
		if (manifest.StudentIds.Length > 0)
		{
			var allowed = (await operations.GetScopedStudentIdsAsync(input)).ToHashSet();
			if (manifest.StudentIds.Any(id => !allowed.Contains(id))) throw new AbpAuthorizationException();
		}
	}

	private static int CompareValues(string? left, string? right)
	{
		if (decimal.TryParse(left, NumberStyles.Number, CultureInfo.InvariantCulture, out var a) &&
			decimal.TryParse(right, NumberStyles.Number, CultureInfo.InvariantCulture, out var b))
			return a.CompareTo(b);
		if (DateOnly.TryParseExact(left, ["yyyy-MM-dd", "dd/MM/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) &&
			DateOnly.TryParseExact(right, ["yyyy-MM-dd", "dd/MM/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var second))
			return first.CompareTo(second);
		return StringComparer.OrdinalIgnoreCase.Compare(left, right);
	}
}
