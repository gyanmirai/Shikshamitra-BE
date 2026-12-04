using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.Statutory;

public sealed partial class EsiStatutoryPreviewReader
{
	public static StatutoryImpactPreviewDto Project(
		EsiStatutoryPreviewCalculation calculation,
		StatutoryImpactPreviewRequestDto input, bool allRows = false)
	{
		IEnumerable<EmployeeStatutoryImpactDto> filtered = calculation.Items;
		var search = input.Search?.Trim();
		if (!string.IsNullOrWhiteSpace(search))
		{
			filtered = filtered.Where(x =>
				x.EmployeeName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
				x.EmployeeIdentifier.Contains(search, StringComparison.OrdinalIgnoreCase));
		}
		if (input.Coverage == "covered")
		{
			filtered = filtered.Where(x => x.IsCovered);
		}
		else if (input.Coverage == "notCovered")
		{
			filtered = filtered.Where(x => !x.IsCovered);
		}
		if (input.Readiness == "ready")
		{
			filtered = filtered.Where(x => x.Issues.Count == 0);
		}
		else if (input.Readiness == "needsAttention")
		{
			filtered = filtered.Where(x => x.Issues.Count > 0);
		}
		if (input.EnrollmentStatuses.Count > 0)
		{
			var statuses = input.EnrollmentStatuses.ToHashSet(StringComparer.OrdinalIgnoreCase);
			filtered = filtered.Where(x => statuses.Contains(x.EnrollmentStatus));
		}

		filtered = ApplySorting(filtered, input.SortBy, input.SortDirection == "desc");
		var totalCount = filtered.Count();
		return new StatutoryImpactPreviewDto
		{
			MonthYear = calculation.MonthYear,
			Summary = calculation.Summary,
			TotalCount = totalCount,
			Page = input.Page,
			PageSize = input.PageSize,
			Items = allRows ? filtered.ToList() : filtered.Skip((int) Math.Min((long) input.Page * input.PageSize, int.MaxValue)).Take(input.PageSize).ToList(),
			GeneratedAtUtc = calculation.GeneratedAtUtc,
			PreviewFingerprint = calculation.PreviewFingerprint
		};
	}

	private static IOrderedEnumerable<EmployeeStatutoryImpactDto> ApplySorting(
		IEnumerable<EmployeeStatutoryImpactDto> source,
		string sortBy,
		bool descending)
	{
		Func<EmployeeStatutoryImpactDto, object> selector = sortBy switch
		{
			"employeeIdentifier" => item => item.EmployeeIdentifier,
			"statutoryWages" => item => item.StatutoryWages,
			"employeeContribution" => item => item.EmployeeContribution,
			"employerContribution" => item => item.EmployerContribution,
			"readiness" => item => item.Issues.Count,
			_ => item => item.EmployeeName
		};
		var ordered = descending
			? source.OrderByDescending(selector)
			: source.OrderBy(selector);
		return ordered.ThenBy(x => x.EmployeeName, StringComparer.OrdinalIgnoreCase)
			.ThenBy(x => x.EmployeeIdentifier, StringComparer.OrdinalIgnoreCase)
			.ThenBy(x => x.EmployeeId);
	}

	private static string CreateSeverity(string code) => EsiStatutoryPresentation.CreateIssue(code).Severity;

	private static StatutoryImpactSummaryDto BuildImpactSummary(
		IReadOnlyCollection<EmployeeStatutoryImpactDto> items, StatutoryEstablishment establishment,
		IReadOnlyList<EarningComponent> activeEarnings, IReadOnlyDictionary<Guid, StatutoryWageTreatment> treatments,
		EsiCalculationSettings calculationSettings)
	{
		var issueCodes = items.SelectMany(x => x.Issues).Select(x => x.Code).Distinct().ToList();
		if ((calculationSettings.EligibilityBasis == "CLASSIFIED_EARNINGS" || calculationSettings.CalculationBasis == "CLASSIFIED_EARNINGS") &&
			activeEarnings.Any(x => treatments.GetValueOrDefault(x.Id, StatutoryWageTreatment.Unclassified) == StatutoryWageTreatment.Unclassified))
			issueCodes.Add(EsiStatutoryCalculator.WageClassificationIssue);
		if (establishment is null || !establishment.CanActivate())
		{
			issueCodes.Add(EsiStatutoryCalculator.EstablishmentInactiveIssue);
		}
		issueCodes = issueCodes.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
		var blockingIssues = issueCodes.Where(code => CreateSeverity(code) != "warning").Select(code => EsiStatutoryPresentation.CreateIssue(
			code, items.Count(item => item.Issues.Any(issue => issue.Code == code)))).ToList();
		return new StatutoryImpactSummaryDto
		{
			EmployeesNeedingAttention = items.Count(x => x.Issues.Count > 0),
			EmployeeCount = items.Count,
			CoveredEmployeeCount = items.Count(x => x.IsCovered),
			EmployeeContributionTotal = items.Sum(x => x.EmployeeContribution),
			EmployerContributionTotal = items.Sum(x => x.EmployerContribution),
			GovernmentContributionTotal = items.Sum(x => x.GovernmentContribution),
			CanActivate = blockingIssues.Count == 0,
			BlockingIssues = blockingIssues
		};
	}
}
