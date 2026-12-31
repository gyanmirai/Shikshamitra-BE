using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Settings;

namespace ShikshaMitra.HR.Payroll.Statutory;

public interface IPayrollStatutoryReadStore
{
	Task<List<EsiPayrollConfiguration>> ConfigurationHistoryAsync();
	Task<EsiPayrollConfiguration?> EffectiveConfigurationAsync(DateTime month);
	Task<List<EsiPolicy>> PoliciesAsync();
	Task<List<StatutoryRuleVersion>> PolicyVersionsAsync(DateTime through);
	Task<List<EmployeeStatutoryProfileVersion>> ProfilesAsync(DateTime month, Guid[] employeeIds);
	Task<List<LegacyPayrollIdentifiers>> LegacyIdentifiersAsync(Guid[] employeeIds);
	Task<List<EmployeeStatutoryEnrollment>> EnrollmentsAsync(Guid[] employeeIds);
	Task<List<PayrollComponentStatutoryTreatment>> TreatmentsAsync(DateTime month);
	Task<List<EarningComponent>> ActiveEarningsAsync();
	Task<List<StatutoryOverride>> OverridesOnAsync(DateTime date, Guid[] employeeIds);
	Task<EsiContributionHistory> ContributionHistoryAsync(Guid[] employeeIds, string[] months);
}

public sealed record LegacyPayrollIdentifiers(Guid EmployeeId, string? EpfNumber, string? UanNumber);

public sealed record EsiContributionHistory(
	IReadOnlyList<EsiContributionMonth> Finalized,
	IReadOnlyList<EsiContributionMonth> Locked,
	IReadOnlyList<EsiContributionCorrection> Settled);

public sealed record EsiContributionMonth(Guid EmployeeId, Guid? TenantId, string MonthYear,
	Guid? RuleId, string? Decision, string? InsuranceNumber, string ConcurrencyStamp);

public sealed record EsiContributionCorrection(Guid EmployeeId, Guid? TenantId, string SourceMonth,
	Guid Id, DateTime? CompletedAt, string? CandidateJson, string ConcurrencyStamp);
