using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Employees;

public class EmployeeActivationReadinessService(
	IEmployeeRepository employeeRepository,
	IRepository<EmployeeCompensationRevision, Guid> compensationRepository,
	IRepository<EmployeeCompensationRevisionLine, Guid> lineRepository,
	Lazy<SalaryTemplateEsiContextResolver> esiContextResolver,
	IAsyncQueryableExecuter asyncExecuter,
	HrSchoolClock schoolClock) : ITransientDependency
{
	public async Task<EmployeeActivationReadinessDto> GetAsync(Guid employeeId)
	{
		var requiredMonth = await GetRequiredMonthAsync(employeeId);
		var revision = await asyncExecuter.FirstOrDefaultAsync(
			(await compensationRepository.GetQueryableAsync())
				.Where(x => x.EmployeeId == employeeId && x.Status == CompensationRevisionStatus.Approved && x.EffectiveMonth <= requiredMonth)
				.OrderByDescending(x => x.EffectiveMonth)
				.ThenByDescending(x => x.RevisionNumber));
		return await EvaluateAsync(employeeId, requiredMonth, revision, null);
	}

	internal async Task<EmployeeActivationReadinessDto> GetForHistoryAsync(Guid employeeId,
		IReadOnlyList<EmployeeCompensationRevision> revisions, ILookup<Guid, EmployeeCompensationRevisionLine> linesByRevision)
	{
		var requiredMonth = await GetRequiredMonthAsync(employeeId);
		var revision = revisions
			.Where(x => x.EmployeeId == employeeId && x.Status == CompensationRevisionStatus.Approved && x.EffectiveMonth <= requiredMonth)
			.MaxBy(x => (x.EffectiveMonth, x.RevisionNumber));
		var earnings = revision == null ? null : linesByRevision[revision.Id].Where(x => x.IsEarning);
		return await EvaluateAsync(employeeId, requiredMonth, revision, earnings);
	}

	private async Task<DateTime> GetRequiredMonthAsync(Guid employeeId)
	{
		var employee = await employeeRepository.GetAsync(employeeId, includeDetails: false)
			?? throw new EntityNotFoundException(typeof(Employee), employeeId);
		var localNow = await schoolClock.TodayAsync();
		var currentMonth = new DateTime(localNow.Year, localNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var joiningMonth = employee.DateOfJoining.HasValue
			? new DateTime(employee.DateOfJoining.Value.Year, employee.DateOfJoining.Value.Month, 1, 0, 0, 0, DateTimeKind.Utc)
			: currentMonth;
		return joiningMonth > currentMonth ? joiningMonth : currentMonth;
	}

	private async Task<EmployeeActivationReadinessDto> EvaluateAsync(Guid employeeId, DateTime requiredMonth,
		EmployeeCompensationRevision? revision, IEnumerable<EmployeeCompensationRevisionLine>? earnings)
	{
		var blockers = revision == null
			? new List<string> { "PAYROLL_SETUP_REQUIRED" }
			: await GetEsiBlockersAsync(employeeId, requiredMonth, revision, earnings);
		return new EmployeeActivationReadinessDto
		{
			CanActivate = blockers.Count == 0,
			RequiredMonth = requiredMonth,
			CompensationRevisionId = revision?.Id,
			BlockerCodes = blockers
		};
	}

	private async Task<List<string>> GetEsiBlockersAsync(Guid employeeId, DateTime month, EmployeeCompensationRevision revision,
		IEnumerable<EmployeeCompensationRevisionLine>? earnings)
	{
		if (revision.EsiManagementMode == EsiManagement.External) return [];
		if (!revision.EsiPolicyId.HasValue) return ["ESI_POLICY_REQUIRED"];
		var resolution = await esiContextResolver.Value.ResolveAsync(month, employeeId, revision.EsiPolicyId,
			legacyApplyPf: revision.PfRuleId.HasValue);
		if (resolution.Context is not { } context)
			return resolution.Warnings.ToList();

		earnings ??= await lineRepository.GetListAsync(x => x.RevisionId == revision.Id && x.IsEarning);
		var wages = earnings.Select(line => new StatutoryWageLine(line.ComponentId ?? line.Id, line.Name, line.Amount,
			context.ComponentTreatments.GetValueOrDefault(line.ComponentId ?? line.Id, StatutoryWageTreatment.Unclassified))).ToList();
		var calculation = EsiStatutoryCalculator.Calculate(month, context.Rule, context.Establishment,
			context.Enrollment, wages, context.Overrides, calculationSettings: context.CalculationSettings, payrollProfile: context.PayrollProfile);
		var blockers = calculation.IssueCodes.Where(x => x is not ("ESI_NUMBER_MISSING" or "ESI_APPLY_DISABLED" or "ESI_BASIS_RECONCILIATION_DIFFERENCE" or "ESI_STATUTORY_ASSESSMENT_UNAVAILABLE")).ToList();
		return blockers.Distinct().ToList();
	}
}
