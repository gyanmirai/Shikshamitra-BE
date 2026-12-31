using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.Statutory;

public class EfCorePayrollStatutoryReadStore(IDbContextProvider<ShikshaMitraDbContext> contexts,
	ICurrentTenant tenant, ICancellationTokenProvider cancellation)
	: IPayrollStatutoryReadStore, ITransientDependency, IUnitOfWorkEnabled
{
	// Compile the live expressions with placeholders. The enumerators are never advanced.
	public static async Task PrepareAsync(ShikshaMitraDbContext db, Guid? school, DateTime month,
		Guid[] employeeIds, CancellationToken token)
	{
		await SchoolReadPlans.CompileAsync(ConfigurationHistory(db), token);
		await SchoolReadPlans.CompileAsync(EffectiveConfiguration(db, month), token);
		await SchoolReadPlans.CompileAsync(Policies(db), token);
		await SchoolReadPlans.CompileAsync(PolicyVersions(db, month), token);
		await SchoolReadPlans.CompileAsync(Profiles(db, school, month, employeeIds), token);
		await SchoolReadPlans.CompileAsync(LegacyIdentifiers(db, school, employeeIds), token);
		await SchoolReadPlans.CompileAsync(Enrollments(db, school, employeeIds), token);
		await SchoolReadPlans.CompileAsync(Treatments(db, month), token);
		await SchoolReadPlans.CompileAsync(ActiveEarnings(db), token);
		await SchoolReadPlans.CompileAsync(OverridesOn(db, month, employeeIds), token);
		string[] months = ["1970-01"];
		await SchoolReadPlans.CompileAsync(Finalized(db, employeeIds, months), token);
		await SchoolReadPlans.CompileAsync(Corrections(db, employeeIds, months), token);
		await SchoolReadPlans.CompileAsync(Locked(db, employeeIds, months), token);
	}

	public async Task<List<EsiPayrollConfiguration>> ConfigurationHistoryAsync() =>
		await ConfigurationHistory(await contexts.GetDbContextAsync()).ToListAsync(cancellation.Token);

	private static IQueryable<EsiPayrollConfiguration> ConfigurationHistory(ShikshaMitraDbContext db) =>
		db.Set<EsiPayrollConfiguration>().AsNoTracking()
			.OrderByDescending(x => x.EffectiveMonth).ThenByDescending(x => x.CreationTime);

	// Save can supersede this version in the same unit of work. Keep its tracking behavior.
	public async Task<EsiPayrollConfiguration?> EffectiveConfigurationAsync(DateTime month) =>
		(await EffectiveConfiguration(await contexts.GetDbContextAsync(), month).ToListAsync(cancellation.Token)).SingleOrDefault();

	private static IQueryable<EsiPayrollConfiguration> EffectiveConfiguration(ShikshaMitraDbContext db, DateTime month) =>
		db.Set<EsiPayrollConfiguration>().Where(x => !x.IsCancelled && x.EffectiveMonth <= month)
			.OrderByDescending(x => x.EffectiveMonth).Take(1);

	public async Task<List<EsiPolicy>> PoliciesAsync() =>
		await Policies(await contexts.GetDbContextAsync()).ToListAsync(cancellation.Token);

	private static IQueryable<EsiPolicy> Policies(ShikshaMitraDbContext db) =>
		db.Set<EsiPolicy>();

	public async Task<List<StatutoryRuleVersion>> PolicyVersionsAsync(DateTime through) =>
		await PolicyVersions(await contexts.GetDbContextAsync(), through).ToListAsync(cancellation.Token);

	private static IQueryable<StatutoryRuleVersion> PolicyVersions(ShikshaMitraDbContext db, DateTime through) =>
		db.Set<StatutoryRuleVersion>()
			.Where(x => x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance &&
				x.IsActive && x.EsiPolicyId != null && x.EffectiveFrom <= through);

	public async Task<List<EmployeeStatutoryProfileVersion>> ProfilesAsync(DateTime month, Guid[] employeeIds) =>
		await Profiles(await contexts.GetDbContextAsync(), tenant.Id, month, employeeIds).ToListAsync(cancellation.Token);

	private static IQueryable<EmployeeStatutoryProfileVersion> Profiles(ShikshaMitraDbContext db, Guid? school, DateTime month, Guid[] employeeIds) =>
		db.Set<EmployeeStatutoryProfileVersion>()
			.Where(x => x.TenantId == school && Enumerable.Contains(employeeIds, x.EmployeeId) &&
				!x.IsSuperseded && x.EffectiveMonth <= month);

	// Payroll details belong to the employee. Never materialize bank data for statutory calculations.
	public async Task<List<LegacyPayrollIdentifiers>> LegacyIdentifiersAsync(Guid[] employeeIds) =>
		await LegacyIdentifiers(await contexts.GetDbContextAsync(), tenant.Id, employeeIds).ToListAsync(cancellation.Token);

	private static IQueryable<LegacyPayrollIdentifiers> LegacyIdentifiers(ShikshaMitraDbContext db, Guid? school, Guid[] employeeIds) =>
		db.Set<EmployeePayrollDetails>()
			.Where(x => x.Employee.TenantId == school && Enumerable.Contains(employeeIds, x.EmployeeId))
			.Select(x => new LegacyPayrollIdentifiers(x.EmployeeId, x.EpfNumber, x.UanNumber));

	public async Task<List<EmployeeStatutoryEnrollment>> EnrollmentsAsync(Guid[] employeeIds) =>
		await Enrollments(await contexts.GetDbContextAsync(), tenant.Id, employeeIds).ToListAsync(cancellation.Token);

	private static IQueryable<EmployeeStatutoryEnrollment> Enrollments(ShikshaMitraDbContext db, Guid? school, Guid[] employeeIds) =>
		db.Set<EmployeeStatutoryEnrollment>()
			.Where(x => x.TenantId == school && x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance &&
				Enumerable.Contains(employeeIds, x.EmployeeId));

	public async Task<List<PayrollComponentStatutoryTreatment>> TreatmentsAsync(DateTime month) =>
		await Treatments(await contexts.GetDbContextAsync(), month).ToListAsync(cancellation.Token);

	private static IQueryable<PayrollComponentStatutoryTreatment> Treatments(ShikshaMitraDbContext db, DateTime month) =>
		db.Set<PayrollComponentStatutoryTreatment>()
			.Where(x => x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance && x.EffectiveFrom <= month &&
				(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= month));

	public async Task<List<EarningComponent>> ActiveEarningsAsync() =>
		await ActiveEarnings(await contexts.GetDbContextAsync()).ToListAsync(cancellation.Token);

	private static IQueryable<EarningComponent> ActiveEarnings(ShikshaMitraDbContext db) =>
		db.Set<EarningComponent>().AsNoTracking()
			.Where(x => x.IsActive);

	public async Task<List<StatutoryOverride>> OverridesOnAsync(DateTime date, Guid[] employeeIds) =>
		await OverridesOn(await contexts.GetDbContextAsync(), date, employeeIds).ToListAsync(cancellation.Token);

	private static IQueryable<StatutoryOverride> OverridesOn(ShikshaMitraDbContext db, DateTime date, Guid[] employeeIds) =>
		db.Set<StatutoryOverride>().AsNoTracking()
			.Where(x => x.SchemeCode == StatutorySchemeCodes.EmployeeStateInsurance && Enumerable.Contains(employeeIds, x.EmployeeId) &&
				x.EffectiveFrom <= date && x.EffectiveTo >= date);

	public async Task<EsiContributionHistory> ContributionHistoryAsync(Guid[] employeeIds, string[] months)
	{
		if (employeeIds.Length == 0 || months.Length == 0) return new([], [], []);
		var db = await contexts.GetDbContextAsync();
		var finalized = await Finalized(db, employeeIds, months).ToListAsync(cancellation.Token);
		var settled = await Corrections(db, employeeIds, months).ToListAsync(cancellation.Token);
		var locked = await Locked(db, employeeIds, months).ToListAsync(cancellation.Token);
		return new(finalized, locked, settled);
	}

	// Even an uncovered finalized slip supersedes the locked calculation for its month.
	private static IQueryable<EsiContributionMonth> Finalized(ShikshaMitraDbContext db, Guid[] employeeIds, string[] months) =>
		db.Set<SalarySlip>().AsNoTracking()
			.Where(x => Enumerable.Contains(employeeIds, x.EmployeeId) && Enumerable.Contains(months, x.MonthYear) &&
				(x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid))
			.Select(x => new EsiContributionMonth(x.EmployeeId, x.TenantId, x.MonthYear,
				x.EmployeeStateInsuranceRuleId, x.EmployeeStateInsuranceCoverageDecision, x.EmployeeStateInsuranceNumber, x.ConcurrencyStamp));

	private static IQueryable<EsiContributionCorrection> Corrections(ShikshaMitraDbContext db, Guid[] employeeIds, string[] months) =>
		db.Set<PayslipCorrection>().AsNoTracking()
			.Where(x => Enumerable.Contains(employeeIds, x.EmployeeId) && Enumerable.Contains(months, x.SourceMonth) &&
				x.Status == "APPLIED" && x.SettlementMonth != null)
			.Select(x => new EsiContributionCorrection(x.EmployeeId, x.TenantId, x.SourceMonth,
				x.Id, x.CompletedAt, x.CandidateJson, x.ConcurrencyStamp));

	private static IQueryable<EsiContributionMonth> Locked(ShikshaMitraDbContext db, Guid[] employeeIds, string[] months) =>
		db.Set<PayrollRunItemSnapshot>().AsNoTracking()
			.Where(x => Enumerable.Contains(employeeIds, x.EmployeeId) && Enumerable.Contains(months, x.MonthYear) &&
				x.IsLocked && x.EmployeeStateInsuranceRuleId != null &&
				(x.EmployeeStateInsuranceCoverageDecision == "WITHIN_WAGE_CEILING" ||
				 x.EmployeeStateInsuranceCoverageDecision == "CONTRIBUTION_PERIOD_CONTINUATION" ||
				 x.EmployeeStateInsuranceCoverageDecision == "FORCE_COVERED_OVERRIDE"))
			.Select(x => new EsiContributionMonth(x.EmployeeId, x.TenantId, x.MonthYear,
				x.EmployeeStateInsuranceRuleId, x.EmployeeStateInsuranceCoverageDecision, x.EmployeeStateInsuranceNumber, x.ConcurrencyStamp));
}
