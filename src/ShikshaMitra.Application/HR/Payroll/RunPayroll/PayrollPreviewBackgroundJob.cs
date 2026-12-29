using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Run as the original requester and own the month lease and the two worker transactions.</summary>
public class PayrollPreviewBackgroundJob(
	IRepository<PayrollPreviewRun, Guid> runs,
	IdentityUserManager users,
	ICurrentTenant tenant,
	ICurrentPrincipalAccessor principalAccessor,
	IUnitOfWorkManager uows,
	IClock clock,
	PayrollSnapshotLockProvider monthLocks,
	PayrollPreviewAttempt attempt,
	PayrollPreviewPublication publication,
	PayrollPreviewOutcomes outcomes) : AsyncBackgroundJob<PayrollPreviewJobArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(PayrollPreviewJobArgs args)
	{
		var started = Stopwatch.GetTimestamp();
		using var activity = new Activity("PayrollPreviewWorker").SetIdFormat(ActivityIdFormat.W3C).Start();
		using var tenantScope = tenant.Change(args.TenantId);
		PayrollPreviewRun run;
		ClaimsPrincipal principal;
		using (var lookup = uows.Begin(requiresNew: true, isTransactional: false))
		{
			run = await runs.GetAsync(args.RunId);
			if (run.IsTerminal) return;
			if (!run.HasCurrentCalculationVersion)
			{
				run.Supersede(clock.Now);
				await runs.UpdateAsync(run, autoSave: true);
				await outcomes.CommitOutcomeAsync(lookup, run, started);
				return;
			}
			var user = await users.FindByIdAsync(run.RequestedBy.ToString());
			if (user == null || !user.IsActive || user.TenantId != args.TenantId)
			{
				await outcomes.RequesterUnavailableAsync(run.Id, started);
				return;
			}
			var claims = new System.Collections.Generic.List<Claim>
			{
				new(AbpClaimTypes.UserId, user.Id.ToString()), new(AbpClaimTypes.UserName, user.UserName)
			};
			if (args.TenantId.HasValue) claims.Add(new Claim(AbpClaimTypes.TenantId, args.TenantId.Value.ToString()));
			claims.AddRange((await users.GetRolesAsync(user)).Select(role => new Claim(AbpClaimTypes.Role, role)));
			principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "PayrollBackgroundJob", AbpClaimTypes.UserName, AbpClaimTypes.Role));
			await lookup.CompleteAsync();
		}
		using var principalScope = principalAccessor.Change(principal);
		int? ownedAttempt = null;
		try
		{
			var (_, _, lockMonth) = PayrollRunRules.ParseMonth(run.Month);
			await monthLocks.WithMonthLockAsync(lockMonth, async checkLease =>
			{
				PayrollPreviewRun? claimed;
				using (var start = uows.Begin(requiresNew: true, isTransactional: true))
				{
					claimed = await attempt.PrepareAsync(args.RunId);
					if (claimed == null) return true;
					// Capture ownership before saving. A failed save may still have reached the database.
					if (!claimed.IsTerminal) ownedAttempt = claimed.Attempts;
					await runs.UpdateAsync(claimed, autoSave: true);
					if (claimed.IsTerminal)
					{
						await outcomes.CommitOutcomeAsync(start, claimed, started);
						return true;
					}
					await start.CompleteAsync();
				}
				using var calculation = uows.Begin(requiresNew: true, isTransactional: true);
				var current = await publication.PublishAsync(claimed, checkLease);
				await outcomes.CommitOutcomeAsync(calculation, current, started);
				return true;
			});
		}
		catch (BusinessException ex) when (ex.Code == HRErrorCodes.PayrollMonthLockBusy)
		{
			// Let ABP retry a genuinely busy writer. Do not acknowledge a still-running job.
			throw;
		}
		catch (Exception ex)
		{
			await outcomes.RecoverAsync(args.RunId, ownedAttempt, ex, activity, started);
		}
	}
}
