using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.Statutory;

public class EsiEnrollmentResolver(IPayrollStatutoryReadStore store,
	EmployeeStatutoryProfileResolver profileResolver, ICurrentTenant tenant)
	: ITransientDependency
{
	public Task<Dictionary<Guid, EmployeeStatutoryEnrollment>> ResolveAsync(DateTime month, IReadOnlyCollection<Guid> employeeIds) =>
		ResolveAsync(month, employeeIds, null);

	internal async Task<Dictionary<Guid, EmployeeStatutoryEnrollment>> ResolveAsync(DateTime month,
		IReadOnlyCollection<Guid> employeeIds, IReadOnlyDictionary<Guid, PayrollStatutoryProfile>? profiles,
		IReadOnlyDictionary<Guid, EmployeeStatutoryEnrollment>? existing = null)
	{
		month = new DateTime(month.Year, month.Month, 1);
		var ids = employeeIds.ToArray();
		var result = existing == null
			? (await store.EnrollmentsAsync(ids)).ToDictionary(x => x.EmployeeId)
			: new Dictionary<Guid, EmployeeStatutoryEnrollment>(existing);
		profiles ??= await profileResolver.ResolveAsync(month, employeeIds, null, result);
		var (start, end) = EsiStatutoryCalculator.GetContributionPeriod(month);
		var months = Enumerable.Range(0, 6).Select(x => start.AddMonths(x)).Where(x => x < month)
			.Select(x => x.ToString("yyyy-MM", CultureInfo.InvariantCulture)).ToArray();
		var (finalized, locked, corrections) = await store.ContributionHistoryAsync(ids, months);
		var finalizedMonths = finalized.Select(x => (x.EmployeeId, x.MonthYear)).ToHashSet();
		var settled = corrections.GroupBy(x => (x.EmployeeId, x.SourceMonth))
			.Select(x => x.OrderByDescending(y => y.CompletedAt).ThenByDescending(y => y.Id).First()).ToList();
		var settledMonths = settled.Select(x => (x.EmployeeId, x.SourceMonth)).ToHashSet();
		var history = finalized.Where(x => !settledMonths.Contains((x.EmployeeId, x.MonthYear)) && x.RuleId != null &&
				x.Decision is "WITHIN_WAGE_CEILING" or
					"CONTRIBUTION_PERIOD_CONTINUATION" or "FORCE_COVERED_OVERRIDE")
			.Concat(locked.Where(x => !finalizedMonths.Contains((x.EmployeeId, x.MonthYear))))
			.Concat(settled.Select(x => new { Correction = x, Candidate = JsonSerializer.Deserialize<RunPayrollItem>(x.CandidateJson!)! })
				.Where(x => x.Candidate.EmployeeStateInsuranceRuleId != null && x.Candidate.EmployeeStateInsuranceCoverageDecision is
					"WITHIN_WAGE_CEILING" or "CONTRIBUTION_PERIOD_CONTINUATION" or "FORCE_COVERED_OVERRIDE")
				.Select(x => new EsiContributionMonth(x.Correction.EmployeeId, x.Correction.TenantId, x.Correction.SourceMonth,
					x.Candidate.EmployeeStateInsuranceRuleId, x.Candidate.EmployeeStateInsuranceCoverageDecision,
					x.Candidate.EmployeeStateInsuranceNumber, x.Correction.ConcurrencyStamp)))
			.ToLookup(x => x.EmployeeId);
		foreach (var employeeId in ids)
		{
			var source = result.GetValueOrDefault(employeeId);
			var prior = history[employeeId].OrderBy(x =>
				DateTime.ParseExact(x.MonthYear, "yyyy-MM", CultureInfo.InvariantCulture)).FirstOrDefault();
			var enteredThisPeriod = source?.CoveredFrom >= start && source?.CoveredFrom <= month;
			if (prior == null && !enteredThisPeriod) continue;
			source ??= new EmployeeStatutoryEnrollment(Guid.Empty, prior!.TenantId, employeeId, "ESI")
			{ ConcurrencyStamp = prior.ConcurrencyStamp };
			var projected = new EmployeeStatutoryEnrollment(source.Id, source.TenantId, source.EmployeeId, source.SchemeCode);
			projected.Update(source.Status == EmployeeStatutoryEnrollmentStatus.RegistrationPending
				? source.Status : EmployeeStatutoryEnrollmentStatus.Covered,
				source.WageCeilingCategory, source.InsuranceNumber ?? prior?.InsuranceNumber,
				source.CoveredFrom ?? start, source.CoveredTo, end, source.StatusReason,
				source.EmployerShareReliefEligible, source.EmployerShareReliefFrom, source.EmployerShareReliefTo,
				source.DisabilityEvidenceReference);
			projected.ConcurrencyStamp = source.ConcurrencyStamp;
			result[employeeId] = projected;
		}
		foreach (var employeeId in ids)
		{
			var profile = profiles[employeeId];
			var existingSource = result.GetValueOrDefault(employeeId);
			if (existingSource == null && profile.VersionId == null && !PayrollSchemeApplication.HasNumber(profile.EsicInsuranceNumber)) continue;
			var source = existingSource ?? new EmployeeStatutoryEnrollment(Guid.Empty, tenant.Id, employeeId, "ESI");
			var insuranceNumber = profile.VersionId == null ? profile.EsicInsuranceNumber ?? source.InsuranceNumber : profile.EsicInsuranceNumber;
			var projected = new EmployeeStatutoryEnrollment(source.Id, source.TenantId, source.EmployeeId, source.SchemeCode);
			projected.Update(PayrollSchemeApplication.HasNumber(insuranceNumber) ? source.Status : EmployeeStatutoryEnrollmentStatus.RegistrationPending,
				source.WageCeilingCategory, insuranceNumber, source.CoveredFrom, source.CoveredTo, source.ContributionPeriodEnd,
				source.StatusReason, source.EmployerShareReliefEligible, source.EmployerShareReliefFrom, source.EmployerShareReliefTo, source.DisabilityEvidenceReference);
			projected.ConcurrencyStamp = source.ConcurrencyStamp;
			result[employeeId] = projected;
		}
		return result;
	}
}
