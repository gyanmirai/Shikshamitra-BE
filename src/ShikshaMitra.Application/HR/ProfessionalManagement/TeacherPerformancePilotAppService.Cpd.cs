using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.TeacherPerformancePilot;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class TeacherPerformancePilotAppService
{
	public async Task<PagedResultDto<TeacherCpdClaimDto>> GetClaimsAsync(bool verify, TeacherPilotPageInput page)
	{
		var actor = await CpdActorAsync(verify ? Permissions.CpdVerify : Permissions.CpdSelf);
		var cohort = await FindCohortAsync(actor);
		if (cohort is null) return new(0, []);
		var staff = await access.ScopedEmployeesAsync(actor, cohort.AcademicYearId);
		var query = from member in await ScopedMembersAsync(actor, cohort)
					join teacher in staff on member.TeacherEmployeeId equals teacher.Id
					where verify ? !member.Closed && teacher.UserId != actor.UserId : teacher.Id == actor.EmployeeId
					join claim in await CpdClaimsAsync(actor) on (Guid?)member.Id equals claim.MemberId
					where !verify || claim.Status != TeacherCpdStatus.Draft
					join decision in (await decisions.Value.GetQueryableAsync()).Where(x => x.TenantId == actor.TenantId)
						on claim.CurrentDecisionId equals (Guid?)decision.Id into history
					from decision in history.DefaultIfEmpty()
					orderby claim.CompletedOn descending, claim.Id
					select new TeacherCpdClaimDto(claim.Id, claim.Revision, member.Id,
						(teacher.FirstName ?? "") + " " + (teacher.LastName ?? ""), claim.Activity, claim.Provider,
						claim.SessionReference, claim.CompletedOn, claim.Kind, claim.Mode, claim.ClaimedAttendanceMinutes, claim.Status,
						decision == null ? null : decision.VerifiedAttendanceMinutes, decision == null ? 0 : decision.CreditedMinutes,
						decision == null ? null : decision.Channel, decision == null ? null : decision.Domain,
						decision == null ? null : decision.ProfileReference, decision == null ? null : decision.Note,
						verify && decision != null ? decision.EvidenceReference : null,
						verify && (claim.Status == TeacherCpdStatus.Submitted || claim.Status == TeacherCpdStatus.Verified ||
							claim.Status == TeacherCpdStatus.Reversed));
		return await PageAsync(query, page);
	}

	public async Task<TeacherPilotCommandResult> CreateClaimAsync(TeacherCpdClaimInput input)
	{
		var actor = await CpdActorAsync(Permissions.CpdSelf, writing: true);
		var cohort = await GetRequiredCohortAsync(actor);
		var member = await AsyncExecuter.SingleOrDefaultAsync((await ScopedMembersAsync(actor, cohort))
			.Where(x => !x.Closed && x.TeacherEmployeeId == actor.EmployeeId))
			?? throw new EntityNotFoundException(typeof(TeacherPilotMember));
		var replay = await ReplayAsync(actor, "create-claim", member.Id, input);
		if (replay is not null) return replay;
		var claim = new TeacherCpdClaim(GuidGenerator.Create(), actor.TenantId, member.Id);
		claim.Expect(input.ExpectedRevision);
		EditClaim(claim, input, await schoolClock.TodayAsync());
		await LockMembershipAsync(member);
		await claims.Value.InsertAsync(claim);
		return await RecordAsync(actor, cohort, claim, "create-claim", member.Id, input);
	}

	public async Task<TeacherPilotCommandResult> SaveClaimAsync(Guid id, TeacherCpdClaimInput input)
	{
		var (actor, cohort, member, claim) = await OwnClaimAsync(id);
		var replay = await ReplayAsync(actor, "save-claim", id, input);
		if (replay is not null) return replay;
		claim.Expect(input.ExpectedRevision);
		EditClaim(claim, input, await schoolClock.TodayAsync());
		await LockMembershipAsync(member);
		await claims.Value.UpdateAsync(claim);
		return await RecordAsync(actor, cohort, claim, "save-claim", id, input);
	}

	public async Task<TeacherPilotCommandResult> SubmitClaimAsync(Guid id, TeacherPilotCommand input)
	{
		var (actor, cohort, member, claim) = await OwnClaimAsync(id);
		var replay = await ReplayAsync(actor, "submit-claim", id, input);
		if (replay is not null) return replay;
		claim.Expect(input.ExpectedRevision);
		claim.Submit();
		await LockMembershipAsync(member);
		await claims.Value.UpdateAsync(claim);
		return await RecordAsync(actor, cohort, claim, "submit-claim", id, input);
	}

	public async Task<TeacherPilotCommandResult> DecideClaimAsync(Guid id, TeacherCpdDecisionInput input)
	{
		var actor = await CpdActorAsync(Permissions.CpdVerify, writing: true);
		var cohort = await GetRequiredCohortAsync(actor);
		var (member, claim) = await FindClaimAsync(actor, cohort, id, verify: true);
		if (member.Closed || member.TeacherEmployeeId == actor.EmployeeId) throw new AbpAuthorizationException();
		var replay = await ReplayAsync(actor, "decide-claim", id, input);
		if (replay is not null) return replay;
		claim.Expect(input.ExpectedRevision);

		if (input.Decision == TeacherCpdStatus.Verified)
		{
			if (claim.CompletedOn < cohort.CpdStartsOn || claim.CompletedOn > cohort.CpdEndsOn ||
				string.IsNullOrWhiteSpace(cohort.WorksheetReference))
				throw new BusinessException(TeacherPilotErrors.InvalidInput);
			if (await claims.Value.AnyAsync(x => x.TenantId == actor.TenantId &&
				(x.MemberId == claim.MemberId || x.EmployeeId == member.TeacherEmployeeId) && x.Id != id &&
				x.Status == TeacherCpdStatus.Verified && x.SessionKey == claim.SessionKey))
				throw new BusinessException(TeacherPilotErrors.Conflict);
		}

		var decision = claim.Decide(GuidGenerator.Create(), actor.UserId, new DateTimeOffset(Clock.Now.ToUniversalTime()), input.Decision,
			input.VerifiedAttendanceMinutes, input.CreditedMinutes, input.Channel, input.Domain,
			cohort.WorksheetReference, input.Note, input.EvidenceReference);
		await LockMembershipAsync(member);
		await decisions.Value.InsertAsync(decision);
		await claims.Value.UpdateAsync(claim);
		return await RecordAsync(actor, cohort, claim, "decide-claim", id, input);
	}

	public async Task<TeacherCpdWorksheetDto> GetWorksheetAsync()
	{
		var actor = await CpdActorAsync(Permissions.CpdWorksheetView);
		var cohort = await GetRequiredCohortAsync(actor);
		if (cohort.WorksheetOfficerUserId != actor.UserId) throw new AbpAuthorizationException();
		var population = await ScopedMembersAsync(actor, cohort);
		var current = from member in population
					  join claim in await CpdClaimsAsync(actor) on (Guid?)member.Id equals claim.MemberId
					  where claim.Status == TeacherCpdStatus.Verified &&
						  claim.CompletedOn >= cohort.CpdStartsOn && claim.CompletedOn <= cohort.CpdEndsOn
					  join decision in (await decisions.Value.GetQueryableAsync()).Where(x => x.TenantId == actor.TenantId)
						  on claim.CurrentDecisionId equals (Guid?)decision.Id
					  where decision.ClaimId == claim.Id && decision.Decision == TeacherCpdStatus.Verified &&
						  decision.Channel != null && decision.Domain != null
					  select new { decision.Channel, decision.Domain, claim.Mode, decision.CreditedMinutes };
		var totals = await AsyncExecuter.ToListAsync(current.GroupBy(x => new { x.Channel, x.Domain, x.Mode })
			.OrderBy(x => x.Key.Channel).ThenBy(x => x.Key.Domain).ThenBy(x => x.Key.Mode)
			.Select(x => new TeacherCpdCreditDto(x.Key.Channel!.Value, x.Key.Domain!.Value, x.Key.Mode, x.Sum(y => y.CreditedMinutes))));
		return new(cohort.WorksheetReference, cohort.CpdStartsOn, cohort.CpdEndsOn, new DateTimeOffset(Clock.Now.ToUniversalTime()),
			await AsyncExecuter.CountAsync(population), await AsyncExecuter.CountAsync(current), totals);
	}

	private async Task<(TeacherPilotActor Actor, TeacherPilotCohort Cohort, TeacherPilotMember Member, TeacherCpdClaim Claim)> OwnClaimAsync(Guid id)
	{
		var actor = await CpdActorAsync(Permissions.CpdSelf, writing: true);
		var cohort = await GetRequiredCohortAsync(actor);
		var (member, claim) = await FindClaimAsync(actor, cohort, id, verify: false);
		return (actor, cohort, member, claim);
	}

	private async Task<(TeacherPilotMember Member, TeacherCpdClaim Claim)> FindClaimAsync(TeacherPilotActor actor,
		TeacherPilotCohort cohort, Guid id, bool verify)
	{
		var query = from member in await ScopedMembersAsync(actor, cohort)
					where !member.Closed && (verify ? member.TeacherEmployeeId != actor.EmployeeId : member.TeacherEmployeeId == actor.EmployeeId)
					join claim in await CpdClaimsAsync(actor) on (Guid?)member.Id equals claim.MemberId
					where claim.Id == id && (!verify || claim.Status != TeacherCpdStatus.Draft)
					select new { Member = member, Claim = claim };
		var result = await AsyncExecuter.SingleOrDefaultAsync(query) ?? throw new EntityNotFoundException(typeof(TeacherCpdClaim));
		return (result.Member, result.Claim);
	}

	private async Task<TeacherPilotActor> CpdActorAsync(string permission, bool writing = false)
	{
		var actor = await access.GetActorAsync(writing);
		actor.Require(permission);
		actor.RequireLane(coaching: false, writing);
		if (writing && await access.HasSchoolCpdPeriodsAsync(actor.TenantId))
			throw new BusinessException(TeacherPilotErrors.Paused);
		if (permission == Permissions.CpdSelf && !actor.EmployeeId.HasValue) throw new AbpAuthorizationException();
		return actor;
	}

	private async Task<IQueryable<TeacherCpdClaim>> CpdClaimsAsync(TeacherPilotActor actor) =>
		(await claims.Value.GetQueryableAsync()).Where(x => x.TenantId == actor.TenantId && x.MemberId.HasValue &&
			!x.PeriodId.HasValue);

	private static void EditClaim(TeacherCpdClaim claim, TeacherCpdClaimInput input, DateOnly today)
	{
		if (input.CompletedOn > today) throw new BusinessException(TeacherPilotErrors.InvalidInput);
		claim.Edit(input.Activity, input.Provider, input.SessionReference, input.CompletedOn, input.Kind, input.Mode, input.ClaimedAttendanceMinutes);
	}
}
