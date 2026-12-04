using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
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
	private static string BuildFingerprint(
		string monthYear,
		StatutoryEstablishment? establishment,
		IEnumerable<PayrollComponentStatutoryTreatment> treatments,
		IEnumerable<EmployeeStatutoryImpactDto> items,
		StatutoryImpactSummaryDto summary,
		object inputEvidence)
	{
		var payload = new
		{
			MonthYear = monthYear,
			InputEvidence = inputEvidence,
			Establishment = establishment is null ? null : new
			{
				establishment.Id,
				establishment.Status,
				establishment.RegistrationNumber,
				establishment.EmployeeCount,
				establishment.CoveredSince,
				establishment.BenefitsActiveFrom,
				establishment.EvidenceReference
			},
			Treatments = treatments
				.Select(x => new { x.ComponentId, x.Treatment, x.EffectiveFrom, x.EffectiveTo })
				.OrderBy(x => x.ComponentId)
				.ThenBy(x => x.EffectiveFrom)
				.ToList(),
			Employees = items
				.Select(x => new
				{
					x.EmployeeId,
					x.IsCovered,
					x.CanCalculate,
					x.CoverageDecisionCode,
					x.StatutoryWages,
					x.WageCeiling,
					x.EmployeeContribution,
					x.EmployerContribution,
					x.GovernmentContribution,
					x.EnrollmentStatus,
					x.WageCeilingCategory,
					x.InsuranceNumber,
					x.ContributionPeriodEnd,
					Issues = x.Issues.Select(issue => issue.Code).OrderBy(code => code).ToList()
				})
				.OrderBy(x => x.EmployeeId)
				.ToList(),
			Summary = new
			{
				summary.EmployeeCount,
				summary.CoveredEmployeeCount,
				summary.EmployeeContributionTotal,
				summary.EmployerContributionTotal,
				summary.GovernmentContributionTotal,
				summary.CanActivate
			}
		};
		var json = JsonSerializer.Serialize(payload);
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
	}

	private static object BuildInputEvidence(
		EsiCalculationSettings calculationSettings, IReadOnlyDictionary<Guid, EsiPolicyResolution> policies,
		IReadOnlyList<Employee> employees, IReadOnlyList<EarningComponent> activeEarnings,
		IReadOnlyDictionary<Guid, PayrollCompensationRevisionResolution> compensation,
		IReadOnlyDictionary<Guid, EmployeeStatutoryEnrollment> enrollments, ILookup<Guid, StatutoryOverride> overrides)
	{
		return new
		{
			CalculationSettings = calculationSettings, PolicyVersions = policies.Values.Select(x => new { x.Policy.Id, RuleId = x.Rule.Id, x.Rule.Version }).OrderBy(x => x.Id),
			Employees = employees.OrderBy(x => x.Id).Select(x => new { x.Id, x.ConcurrencyStamp }).ToList(),
			Earnings = activeEarnings.OrderBy(x => x.Id).Select(x => new { x.Id, x.ConcurrencyStamp }).ToList(),
			Compensation = compensation.OrderBy(x => x.Key).Select(x => new
			{
				EmployeeId = x.Key,
				x.Value.Revision.Id,
				x.Value.Revision.ConcurrencyStamp, x.Value.Revision.EsiPolicyId, x.Value.Revision.EsiManagementMode,
				// Statutory deduction source IDs are generated during projection and are not ESI inputs.
				Components = x.Value.Components.Where(component => component.IsEarning).OrderBy(component => component.Id).Select(component => new
				{ component.Id, component.ComponentId, component.IsEarning, component.Amount }).ToList()
			}).ToList(),
			Enrollments = enrollments.Values.OrderBy(x => x.EmployeeId).Select(x => new
			{
				x.EmployeeId,
				x.ConcurrencyStamp,
				x.Status,
				x.WageCeilingCategory,
				x.InsuranceNumber,
				x.CoveredFrom,
				x.CoveredTo,
				x.ContributionPeriodEnd,
				x.StatusReason,
				x.EmployerShareReliefEligible,
				x.EmployerShareReliefFrom,
				x.EmployerShareReliefTo,
				x.DisabilityEvidenceReference
			}).ToList(),
			Overrides = overrides.SelectMany(x => x).OrderBy(x => x.Id).Select(x => new
			{
				x.Id,
				x.EmployeeId,
				x.ConcurrencyStamp,
				x.OverrideType,
				x.Amount,
				x.Reason,
				x.EvidenceReference,
				x.EffectiveFrom,
				x.EffectiveTo,
				x.ApprovedByUserId
			}).ToList()
		};
	}
}
