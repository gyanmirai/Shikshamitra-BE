using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using ShikshaMitra.Security.Authenticator;
using ShikshaMitra.TenantSettings.InitialSetup;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Threading;
using Volo.Abp.Uow;
using Volo.Abp.Users;

namespace ShikshaMitra.HostTenants;

[Authorize, DisableAuditing, RemoteService(false)]
public class SchoolSupportAppService(
	IdentityUserManager users, HostIdentityGuard host, TenantActivityChecker activity,
	IRepository<SchoolSupportGrant, Guid> grants, IRepository<SchoolSupportRead, Guid> reads,
	IInitialSetupQuery setup, ICancellationTokenProvider cancellation, IDataProtectionProvider protection,
	TimeProvider time, IUnitOfWorkManager units) : ShikshaMitraAppService, ISchoolSupportAppService
{
	private sealed record Request(Guid School, Guid Case, Guid Operator, string Stamp);
	private readonly ITimeLimitedDataProtector tickets = protection
		.CreateProtector("ShikshaMitra.Support.SetupDiagnostics.v1").ToTimeLimitedDataProtector();
	private DateTime Now => time.GetUtcNow().UtcDateTime;

	[Authorize(HostTenantConsts.SupportDiagnostics)]
	public virtual async Task<SupportRequestDto> RequestAsync(SupportRequestInput input)
	{
		var actor = await OperatorAsync();
		if (input.SchoolId == Guid.Empty || input.CaseId == Guid.Empty) throw new AbpAuthorizationException();
		var request = new Request(input.SchoolId, input.CaseId, actor.Id, actor.SecurityStamp);
		return new(actor.Id, tickets.Protect(JsonSerializer.Serialize(request), TimeSpan.FromMinutes(15)));
	}

	[Authorize(HostTenantConsts.ManageSupport)]
	public virtual async Task<SupportGrantDto> ApproveAsync(SupportApprovalInput input)
	{
		var school = await RequireSchoolAsync();
		var actor = CurrentUser.GetId();
		var request = ReadTicket(input.Ticket);
		if (request.School != school || request.Operator != input.OperatorId || request.Case != input.CaseId ||
			actor == request.Operator) throw new AbpAuthorizationException();

		using var scope = CurrentTenant.Change(null);
		using var unit = units.Begin(requiresNew: true, isTransactional: true);
		var requester = await users.FindByIdAsync(request.Operator.ToString());
		if (requester == null || requester.SecurityStamp != request.Stamp || !await EligibleAsync(requester))
			throw new AbpAuthorizationException();

		var previous = await grants.FindAsync(x => x.TargetTenantId == school && x.CaseId == request.Case);
		if (previous != null)
		{
			if (!previous.Allows(request.Operator, Now) || previous.ApprovedBy != actor)
				throw new AbpAuthorizationException();
			var count = await reads.CountAsync(x => x.GrantId == previous.Id);
			await unit.CompleteAsync();
			return Map(previous, count);
		}

		var grant = new SchoolSupportGrant(GuidGenerator.Create(), school, request.Operator, request.Case, actor, Now);
		await grants.InsertAsync(grant);
		await unit.CompleteAsync();
		return Map(grant, 0);
	}

	[Authorize(HostTenantConsts.ManageSupport)]
	public virtual async Task<List<SupportGrantDto>> GetSchoolGrantsAsync()
	{
		var school = await RequireSchoolAsync();
		using var scope = CurrentTenant.Change(null);
		using var unit = units.Begin(requiresNew: true, isTransactional: false);
		var query = (await grants.GetQueryableAsync()).Where(x => x.TargetTenantId == school);
		var now = Now;
		var active = await ListAsync(query.Where(x => x.RevokedAtUtc == null && x.ExpiresAtUtc > now)
			.OrderByDescending(x => x.ApprovedAtUtc));
		active.AddRange(await ListAsync(query.Where(x => x.RevokedAtUtc != null || x.ExpiresAtUtc <= now)
			.OrderByDescending(x => x.ApprovedAtUtc).Take(50)));
		await unit.CompleteAsync();
		return active;
	}

	[Authorize(HostTenantConsts.ManageSupport)]
	public virtual async Task RevokeAsync(Guid id)
	{
		var school = await RequireSchoolAsync();
		var actor = CurrentUser.GetId();
		using var scope = CurrentTenant.Change(null);
		using var unit = units.Begin(requiresNew: true, isTransactional: true);
		var grant = await grants.FindAsync(x => x.TargetTenantId == school && x.Id == id)
			?? throw new AbpAuthorizationException();
		if (grant.RevokedAtUtc == null)
		{
			grant.Revoke(actor, Now);
			await grants.UpdateAsync(grant);
		}
		await unit.CompleteAsync();
	}

	[Authorize(HostTenantConsts.SupportDiagnostics)]
	public virtual async Task<List<SupportGrantDto>> GetMineAsync()
	{
		var actor = await OperatorAsync();
		var now = Now;
		return await ListAsync((await grants.GetQueryableAsync()).Where(x => x.OperatorId == actor.Id &&
			x.RevokedAtUtc == null && x.ApprovedAtUtc <= now && x.ExpiresAtUtc > now).OrderBy(x => x.ExpiresAtUtc));
	}

	[Authorize(HostTenantConsts.SupportDiagnostics), UnitOfWork(true)]
	public virtual async Task<SupportDiagnosticsDto> ReadAsync(Guid id)
	{
		var actor = await OperatorAsync();
		var grant = await grants.FindAsync(x => x.Id == id && x.OperatorId == actor.Id)
			?? throw new AbpAuthorizationException();
		if (!grant.Allows(actor.Id, Now) || !await activity.IsActiveAsync(grant.TargetTenantId))
			throw new AbpAuthorizationException();

		bool completed, ready;
		using (CurrentTenant.Change(grant.TargetTenantId))
		using (var unit = units.Begin(requiresNew: true, isTransactional: false))
		{
			completed = await setup.IsCompletedAsync(grant.TargetTenantId, cancellation.Token);
			ready = await setup.IsReadyAsync(grant.TargetTenantId, null, null, cancellation.Token);
			await unit.CompleteAsync();
		}

		if (!await grants.AnyAsync(x => x.Id == id && x.OperatorId == actor.Id && x.RevokedAtUtc == null))
			throw new AbpAuthorizationException();
		var accessedAt = Now;
		if (!grant.Allows(actor.Id, accessedAt)) throw new AbpAuthorizationException();
		await reads.InsertAsync(new SchoolSupportRead(GuidGenerator.Create(), grant, actor.Id, accessedAt), autoSave: true);
		return new(completed, ready, grant.ExpiresAtUtc);
	}

	private async Task<Guid> RequireSchoolAsync()
	{
		if (CurrentTenant.Id is not Guid school || CurrentUser.TenantId != school ||
			CurrentUser.FindClaim(AbpClaimTypes.ImpersonatorUserId) != null ||
			!await EnrolledAdministrator.IsEligibleAsync(users, await users.FindByIdAsync(CurrentUser.GetId().ToString()), school) ||
			!await activity.IsActiveAsync(school)) throw new AbpAuthorizationException();
		return school;
	}

	private async Task<IdentityUser> OperatorAsync()
	{
		var actor = await host.CheckAsync();
		if (CurrentUser.FindClaim(AbpClaimTypes.ImpersonatorUserId) != null || !await EligibleAsync(actor))
			throw new AbpAuthorizationException();
		return actor;
	}

	private async Task<bool> EligibleAsync(IdentityUser actor) =>
		actor.TenantId == null && actor.IsActive && actor.TwoFactorEnabled &&
		!actor.ShouldChangePasswordOnNextLogin && !await users.IsLockedOutAsync(actor);

	private Request ReadTicket(string value)
	{
		try
		{
			return JsonSerializer.Deserialize<Request>(tickets.Unprotect(value)) ?? throw new AbpAuthorizationException();
		}
		catch (CryptographicException) { throw new AbpAuthorizationException(); }
		catch (FormatException) { throw new AbpAuthorizationException(); }
	}

	private async Task<List<SupportGrantDto>> ListAsync(IQueryable<SchoolSupportGrant> query)
	{
		var history = await reads.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(query.Select(x => new
		{
			Grant = x, Count = history.Count(r => r.GrantId == x.Id)
		}));
		return rows.Select(row => Map(row.Grant, row.Count)).ToList();
	}

	private static SupportGrantDto Map(SchoolSupportGrant grant, int count) =>
		new(grant.Id, grant.TargetTenantId, grant.CaseId, grant.OperatorId, grant.ApprovedAtUtc,
			grant.ExpiresAtUtc, grant.RevokedAtUtc, count);
}
