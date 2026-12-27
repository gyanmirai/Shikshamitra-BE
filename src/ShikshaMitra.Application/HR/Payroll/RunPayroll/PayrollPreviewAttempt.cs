using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Authorize and prepare a run under the revision lock. The worker saves the resulting transition.</summary>
public sealed class PayrollPreviewAttempt(
	IPermissionChecker permissions,
	IPayrollInputRevisionStore revisions,
	IRepository<PayrollPreviewRun, Guid> runs,
	IClock clock,
	PayrollScopedEmployeeResolver scopeResolver,
	PayrollIneligibleRowCleaner ineligibleRowCleaner,
	EsiPayrollConfigurationResolver esiConfigurations) : ITransientDependency
{
	internal const int MaxAttempts = 3;

	internal async Task<PayrollPreviewRun?> PrepareAsync(Guid runId)
	{
		if (!await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View))
			throw new BusinessException(HRErrorCodes.PayrollPreviewNotFound);
		await revisions.LockAsync();
		var run = await runs.GetAsync(runId);
		if (run.IsTerminal) return null;
		if (!run.HasCurrentCalculationVersion)
		{
			run.Supersede(clock.Now);
			return run;
		}
		if (run.Attempts >= MaxAttempts)
		{
			run.Fail(HRErrorCodes.PayrollPreviewFailed, clock.Now);
			return run;
		}

		var (year, month, monthKey) = PayrollRunRules.ParseMonth(run.Month);
		var allScopedEmployees = await scopeResolver.GetScopedEmployeesAsync(false);
		var eligibleEmployees = await scopeResolver.GetScopedPayrollEmployeesAsync(year, month, false);
		if (PayrollPreviewRunAppService.ScopeFingerprint(eligibleEmployees.Select(x => x.Id)) != run.ScopeFingerprint)
			throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		await ineligibleRowCleaner.CleanupAsync(monthKey, allScopedEmployees, eligibleEmployees);
		if (eligibleEmployees.Count > 0)
			await esiConfigurations.EnsureDefaultAsync();
		run.Start(await revisions.ReadMonthAsync(run.Month), clock.Now);
		return run;
	}
}
