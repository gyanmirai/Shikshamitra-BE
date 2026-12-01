using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.TeacherPerformancePilot;

namespace ShikshaMitra.HR.ProfessionalManagement;

[Authorize, RemoteService(false), DisableAuditing, UnitOfWork(true)]
public partial class TeacherPerformancePilotAppService(TeacherPerformancePilotAccess access,
	IRepository<AcademicYear, Guid> years, IRepository<TeacherPilotCohort, Guid> cohorts,
	IRepository<TeacherPilotMember, Guid> members, IRepository<TeacherGrowthPlan, Guid> plans,
	IRepository<TeacherCpdClaim, Guid> claims, IRepository<TeacherCpdVerification, Guid> decisions,
	IRepository<TeacherPilotCommandReceipt, Guid> receipts, HrAuditWriter audit)
	: ApplicationService, ITeacherPerformancePilotAppService
{
	public async Task<TeacherPilotContextDto> GetContextAsync()
	{
		var actor = await access.GetActorAsync();
		var cohort = await FindCohortAsync(actor);
		var ownEnrollment = cohort is not null && actor.EmployeeId.HasValue &&
			await AsyncExecuter.AnyAsync((await ScopedMembersAsync(actor, cohort))
				.Where(x => x.TeacherEmployeeId == actor.EmployeeId && !x.Closed));
		return new(actor.Mode == TeacherPilotMode.Paused, actor.Coaching, actor.Cpd, cohort?.Name, ownEnrollment);
	}

	public async Task<TeacherPilotCohortDto?> GetCohortAsync()
	{
		var actor = await SetupActorAsync();
		var cohort = await FindCohortAsync(actor);
		return cohort is null ? null : new(cohort.Id, cohort.Revision, cohort.AcademicYearId, cohort.Name,
			cohort.StartsOn, cohort.EndsOn, cohort.CpdStartsOn, cohort.CpdEndsOn, cohort.GoalPrompt,
			cohort.GujaratiPrompt, cohort.WorksheetReference, cohort.WorksheetOfficerUserId);
	}

	public async Task<IReadOnlyList<TeacherPilotYearDto>> GetYearsAsync()
	{
		var actor = await SetupActorAsync();
		return await AsyncExecuter.ToListAsync((await years.GetQueryableAsync()).Where(x => x.TenantId == actor.TenantId)
			.OrderByDescending(x => x.StartDate).ThenBy(x => x.Id).Take(100).Select(x => new TeacherPilotYearDto(x.Id, x.Name)));
	}

	public async Task<PagedResultDto<TeacherPilotEmployeeDto>> GetEmployeeOptionsAsync(Guid academicYearId, string? search, TeacherPilotPageInput page)
	{
		var actor = await SetupActorAsync();
		var query = await access.ScopedEmployeesAsync(actor, academicYearId);
		if (!string.IsNullOrWhiteSpace(search))
		{
			var term = search.Trim().ToUpperInvariant();
			if (term.Length > 160) throw new BusinessException(TeacherPilotErrors.InvalidInput);
			query = query.Where(x => x.EmployeeCode.ToUpper().Contains(term) ||
				((x.FirstName ?? "") + " " + (x.LastName ?? "")).ToUpper().Contains(term));
		}
		return await PageAsync(query.OrderBy(x => x.FirstName).ThenBy(x => x.LastName).ThenBy(x => x.Id)
			.Select(x => new TeacherPilotEmployeeDto(x.Id, x.UserId!.Value,
				(x.FirstName ?? "") + " " + (x.LastName ?? ""), x.EmployeeCode)), page);
	}

	public async Task<PagedResultDto<TeacherPilotMemberDto>> GetMembersAsync(TeacherPilotPageInput page)
	{
		var actor = await SetupActorAsync();
		var cohort = await FindCohortAsync(actor);
		if (cohort is null) return new(0, []);
		var staff = await access.ScopedEmployeesAsync(actor, cohort.AcademicYearId);
		var query = from member in await ScopedMembersAsync(actor, cohort)
					join teacher in staff on member.TeacherEmployeeId equals teacher.Id
					join mentor in staff on member.MentorEmployeeId equals mentor.Id into mentors
					from mentor in mentors.DefaultIfEmpty()
					orderby teacher.FirstName, teacher.LastName, member.Id
					select new TeacherPilotMemberDto(member.Id, member.Revision, member.TeacherEmployeeId,
						(teacher.FirstName ?? "") + " " + (teacher.LastName ?? ""), member.MentorEmployeeId,
						mentor == null ? "" : (mentor.FirstName ?? "") + " " + (mentor.LastName ?? ""), member.Closed);
		return await PageAsync(query, page);
	}

	public async Task<TeacherPilotCommandResult> SaveCohortAsync(TeacherPilotCohortInput input)
	{
		var actor = await SetupActorAsync(writing: true);
		var replay = await ReplayAsync(actor, "cohort", null, input);
		if (replay is not null) return replay;

		var year = await years.FindAsync(x => x.Id == input.AcademicYearId && x.TenantId == actor.TenantId);
		if (year is null || input.StartsOn < DateOnly.FromDateTime(year.StartDate) ||
			input.EndsOn > DateOnly.FromDateTime(year.EndDate))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		if (!await AsyncExecuter.AnyAsync(await access.ScopedEmployeesAsync(actor, year.Id)))
			throw new AbpAuthorizationException();
		if (input.WorksheetOfficerUserId is Guid officer)
		{
			await access.RequireUserActionAsync(officer, Permissions.CpdWorksheetView);
			if (!await AsyncExecuter.AnyAsync((await access.ScopedEmployeesAsync(actor, year.Id)).Where(x => x.UserId == officer)))
				throw new AbpAuthorizationException();
		}
		if (actor.Cpd && string.IsNullOrWhiteSpace(input.WorksheetReference))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);

		var cohort = await FindCohortAsync(actor);
		var creating = cohort is null;
		cohort ??= new TeacherPilotCohort(GuidGenerator.Create(), actor.TenantId);
		cohort.Expect(input.ExpectedRevision);
		cohort.Configure(input.AcademicYearId, input.Name, input.StartsOn, input.EndsOn, input.CpdStartsOn,
			input.CpdEndsOn, input.GoalPrompt, input.GujaratiPrompt, input.WorksheetReference,
			input.WorksheetOfficerUserId, !creating && await members.AnyAsync(x => x.TenantId == actor.TenantId && x.CohortId == cohort.Id));
		if (creating) await cohorts.InsertAsync(cohort);
		else await cohorts.UpdateAsync(cohort);
		return await RecordAsync(actor, cohort, cohort, "cohort", null, input);
	}

	public async Task<TeacherPilotCommandResult> EnrollAsync(TeacherPilotMemberInput input)
	{
		var actor = await SetupActorAsync(writing: true);
		var cohort = await GetRequiredCohortAsync(actor);
		await access.RequireStaffAsync(actor, cohort.AcademicYearId, input.TeacherEmployeeId);
		await access.RequireMentorAsync(actor, cohort.AcademicYearId, input.TeacherEmployeeId, input.MentorEmployeeId);
		var replay = await ReplayAsync(actor, "enroll", cohort.Id, input);
		if (replay is not null) return replay;

		cohort.Expect(input.ExpectedRevision);
		if (await members.AnyAsync(x => x.TenantId == actor.TenantId && x.CohortId == cohort.Id && x.TeacherEmployeeId == input.TeacherEmployeeId))
			throw new BusinessException(TeacherPilotErrors.Conflict);
		var member = new TeacherPilotMember(GuidGenerator.Create(), actor.TenantId, cohort, input.TeacherEmployeeId, input.MentorEmployeeId);
		cohort.RegisterEnrollment();
		await cohorts.UpdateAsync(cohort, autoSave: true);
		await members.InsertAsync(member);
		return await RecordAsync(actor, cohort, member, "enroll", cohort.Id, input);
	}

	public async Task<TeacherPilotCommandResult> ReassignAsync(Guid memberId, TeacherPilotReassignInput input)
	{
		var actor = await SetupActorAsync(writing: true);
		var cohort = await GetRequiredCohortAsync(actor);
		var member = await FindMemberAsync(actor, cohort, memberId);
		await access.RequireMentorAsync(actor, cohort.AcademicYearId, member.TeacherEmployeeId, input.MentorEmployeeId);
		var replay = await ReplayAsync(actor, "reassign", memberId, input);
		if (replay is not null) return replay;
		member.Expect(input.ExpectedRevision);
		member.Reassign(input.MentorEmployeeId, input.Reason);
		await members.UpdateAsync(member);
		var plan = await FindPlanAsync(actor, memberId);
		if (plan is { ObservationShared: false, FollowUpDueOn: not null })
		{
			plan.ForgetUnsharedObservation();
			await plans.UpdateAsync(plan);
		}
		return await RecordAsync(actor, cohort, member, "reassign", memberId, input);
	}

	public async Task<TeacherPilotCommandResult> CloseMemberAsync(Guid memberId, TeacherPilotCommand input)
	{
		var actor = await SetupActorAsync(writing: true);
		var cohort = await GetRequiredCohortAsync(actor);
		var member = await FindMemberAsync(actor, cohort, memberId);
		var replay = await ReplayAsync(actor, "close-member", memberId, input);
		if (replay is not null) return replay;
		member.Expect(input.ExpectedRevision);
		member.Close();
		await members.UpdateAsync(member);
		return await RecordAsync(actor, cohort, member, "close-member", memberId, input);
	}

	private async Task<TeacherPilotActor> SetupActorAsync(bool writing = false)
	{
		var actor = await access.GetActorAsync(writing);
		actor.Require(Permissions.ManageCohort);
		if (writing) actor.RequireWritable();
		return actor;
	}

	private Task<TeacherPilotCohort?> FindCohortAsync(TeacherPilotActor actor) =>
		cohorts.FindAsync(x => x.TenantId == actor.TenantId);

	private async Task<TeacherPilotCohort> GetRequiredCohortAsync(TeacherPilotActor actor) =>
		await FindCohortAsync(actor) ?? throw new EntityNotFoundException(typeof(TeacherPilotCohort));

	private async Task<IQueryable<TeacherPilotMember>> ScopedMembersAsync(TeacherPilotActor actor, TeacherPilotCohort cohort)
	{
		var staff = await access.ScopedEmployeesAsync(actor, cohort.AcademicYearId);
		return (await members.GetQueryableAsync()).Where(x => x.TenantId == actor.TenantId && x.CohortId == cohort.Id &&
			staff.Select(e => e.Id).Contains(x.TeacherEmployeeId));
	}

	private async Task<TeacherPilotMember> FindMemberAsync(TeacherPilotActor actor, TeacherPilotCohort cohort, Guid memberId) =>
		await AsyncExecuter.SingleOrDefaultAsync((await ScopedMembersAsync(actor, cohort)).Where(x => x.Id == memberId))
			?? throw new EntityNotFoundException(typeof(TeacherPilotMember));

	private Task<TeacherGrowthPlan?> FindPlanAsync(TeacherPilotActor actor, Guid memberId) =>
		plans.FindAsync(x => x.TenantId == actor.TenantId && x.MemberId == memberId);

	private async Task LockMembershipAsync(TeacherPilotMember member)
	{
		if (member.Closed) throw new BusinessException(TeacherPilotErrors.Conflict);
		member.RecordActivity();
		await members.UpdateAsync(member, autoSave: true);
	}

	private async Task<TeacherPilotCommandResult?> ReplayAsync(TeacherPilotActor actor, string operation, Guid? target, TeacherPilotCommand input)
	{
		if (input.RequestId == Guid.Empty) throw new BusinessException(TeacherPilotErrors.InvalidInput);
		var receipt = await receipts.FindAsync(x => x.TenantId == actor.TenantId && x.ActorId == actor.UserId && x.RequestId == input.RequestId);
		if (receipt is null) return null;
		if (!string.Equals(receipt.Digest, Digest(operation, target, input), StringComparison.Ordinal))
			throw new BusinessException(TeacherPilotErrors.Conflict);
		return new(receipt.ResourceId, receipt.AppliedRevision, true);
	}

	private async Task<TeacherPilotCommandResult> RecordAsync(TeacherPilotActor actor, TeacherPilotCohort cohort, TeacherPilotRecord record,
		string operation, Guid? target, TeacherPilotCommand input)
	{
		await receipts.InsertAsync(new TeacherPilotCommandReceipt(GuidGenerator.Create(), actor.TenantId, actor.UserId, input.RequestId,
			Digest(operation, target, input), record.Id, record.Revision, DateTimeOffset.UtcNow));
		await audit.WriteAsync(cohort.AcademicYearId, "TeacherPerformancePilot", record.Id, "Teacher performance pilot",
			operation, "Teacher performance pilot transition.", context: new { record.Revision, input.RequestId });
		return new(record.Id, record.Revision, false);
	}

	private static string Digest(string operation, Guid? target, TeacherPilotCommand input) =>
		Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { operation, target, Body = (object)input })));

	private async Task<PagedResultDto<T>> PageAsync<T>(IQueryable<T> query, TeacherPilotPageInput page) =>
		new(await AsyncExecuter.LongCountAsync(query), await AsyncExecuter.ToListAsync(query.Skip(page.SkipCount).Take(page.MaxResultCount)));

	private static DateOnly Today() => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromMinutes(330)).DateTime);
}
