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
public partial class TeacherPerformancePilotAppService(HrSchoolClock schoolClock, TeacherPerformancePilotAccess access,
	IRepository<AcademicYear, Guid> years, IRepository<TeacherPilotCohort, Guid> cohorts,
	Lazy<IRepository<TeacherPilotMember, Guid>> members, Lazy<IRepository<TeacherGrowthPlan, Guid>> plans,
	Lazy<IRepository<TeacherCpdClaim, Guid>> claims, Lazy<IRepository<TeacherCpdVerification, Guid>> decisions,
	Lazy<IRepository<TeacherPilotCommandReceipt, Guid>> receipts, Lazy<HrAuditWriter> audit)
	: ApplicationService, ITeacherPerformancePilotAppService
{
	public async Task<TeacherPilotContextDto> GetContextAsync()
	{
		var actor = await access.GetActorAsync();
		var year = await CurrentYearAsync(actor);
		var cohort = await FindCohortAsync(actor, year);
		var schoolCpd = actor.Cpd && await access.HasSchoolCpdPeriodsAsync(actor.TenantId);
		var own = year is not null && actor.EmployeeId.HasValue &&
			((actor.Coaching && actor.Can(Permissions.GrowthSelf)) || (actor.Cpd && !schoolCpd && actor.Can(Permissions.CpdSelf))) &&
			await AsyncExecuter.AnyAsync((await access.ScopedEmployeesAsync(actor, year.Id)).Where(x => x.Id == actor.EmployeeId));
		var member = own && cohort != null ? await members.Value.FindAsync(x => x.TenantId == actor.TenantId &&
			x.CohortId == cohort.Id && x.TeacherEmployeeId == actor.EmployeeId) : null;
		return new(actor.Mode == TeacherPilotMode.Paused, actor.Coaching, actor.Cpd, cohort?.Name, member is { Closed: false },
			own && member is null && actor.Mode != TeacherPilotMode.Paused, schoolCpd,
			cohort?.StartsOn ?? (year == null ? null : DateOnly.FromDateTime(year.StartDate)),
			cohort?.EndsOn ?? (year == null ? null : DateOnly.FromDateTime(year.EndDate)));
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
		var year = await CurrentYearAsync(actor);
		return year == null ? [] : [new TeacherPilotYearDto(year.Id, year.Name)];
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

	private async Task<TeacherPilotActor> SetupActorAsync(bool writing = false)
	{
		var actor = await access.GetActorAsync(writing);
		actor.Require(Permissions.ManageCohort);
		if (writing) actor.RequireWritable();
		return actor;
	}

	private async Task<AcademicYear?> CurrentYearAsync(TeacherPilotActor actor)
	{
		var today = (await schoolClock.ReadAsync()).LocalDate;
		var tomorrow = today.AddDays(1);
		return await AsyncExecuter.FirstOrDefaultAsync((await years.GetQueryableAsync())
			.Where(x => x.TenantId == actor.TenantId && x.StartDate < tomorrow && x.EndDate >= today)
			.OrderByDescending(x => x.StartDate).ThenBy(x => x.Id));
	}

	private async Task<TeacherPilotCohort?> FindCohortAsync(TeacherPilotActor actor) =>
		await FindCohortAsync(actor, await CurrentYearAsync(actor));

	private async Task<TeacherPilotCohort?> FindCohortAsync(TeacherPilotActor actor, AcademicYear? year) =>
		year is null ? null : await cohorts.FindAsync(x => x.TenantId == actor.TenantId && x.AcademicYearId == year.Id);

	private async Task<TeacherPilotCohort> GetRequiredCohortAsync(TeacherPilotActor actor) =>
		await FindCohortAsync(actor) ?? throw new EntityNotFoundException(typeof(TeacherPilotCohort));

	private async Task<IQueryable<TeacherPilotMember>> ScopedMembersAsync(TeacherPilotActor actor, TeacherPilotCohort cohort)
	{
		var staff = await access.ScopedEmployeesAsync(actor, cohort.AcademicYearId);
		return (await members.Value.GetQueryableAsync()).Where(x => x.TenantId == actor.TenantId && x.CohortId == cohort.Id &&
			staff.Select(e => e.Id).Contains(x.TeacherEmployeeId));
	}

	private async Task<TeacherPilotMember> FindMemberAsync(TeacherPilotActor actor, TeacherPilotCohort cohort, Guid memberId) =>
		await AsyncExecuter.SingleOrDefaultAsync((await ScopedMembersAsync(actor, cohort)).Where(x => x.Id == memberId))
			?? throw new EntityNotFoundException(typeof(TeacherPilotMember));

	private Task<TeacherGrowthPlan?> FindPlanAsync(TeacherPilotActor actor, Guid memberId) =>
		plans.Value.FindAsync(x => x.TenantId == actor.TenantId && x.MemberId == memberId);

	private async Task LockMembershipAsync(TeacherPilotMember member)
	{
		if (member.Closed) throw new BusinessException(TeacherPilotErrors.Conflict);
		member.RecordActivity();
		await members.Value.UpdateAsync(member, autoSave: true);
	}

	private async Task<TeacherPilotCommandResult?> ReplayAsync(TeacherPilotActor actor, string operation, Guid? target, TeacherPilotCommand input)
	{
		if (input.RequestId == Guid.Empty) throw new BusinessException(TeacherPilotErrors.InvalidInput);
		var receipt = await receipts.Value.FindAsync(x => x.TenantId == actor.TenantId && x.ActorId == actor.UserId && x.RequestId == input.RequestId);
		if (receipt is null) return null;
		if (!string.Equals(receipt.Digest, Digest(operation, target, input), StringComparison.Ordinal))
			throw new BusinessException(TeacherPilotErrors.Conflict);
		return new(receipt.ResourceId, receipt.AppliedRevision, true);
	}

	private async Task<TeacherPilotCommandResult> RecordAsync(TeacherPilotActor actor, TeacherPilotCohort cohort, TeacherPilotRecord record,
		string operation, Guid? target, TeacherPilotCommand input)
	{
		await receipts.Value.InsertAsync(new TeacherPilotCommandReceipt(GuidGenerator.Create(), actor.TenantId, actor.UserId, input.RequestId,
			Digest(operation, target, input), record.Id, record.Revision, new DateTimeOffset(Clock.Now.ToUniversalTime())));
		await audit.Value.WriteAsync(cohort.AcademicYearId, "TeacherPerformancePilot", record.Id, "Staff development",
			operation, "Staff development transition.", context: new { record.Revision, input.RequestId });
		return new(record.Id, record.Revision, false);
	}

	private static string Digest(string operation, Guid? target, TeacherPilotCommand input) =>
		Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { operation, target, Body = (object)input })));

	private async Task<PagedResultDto<T>> PageAsync<T>(IQueryable<T> query, TeacherPilotPageInput page) =>
		new(await AsyncExecuter.LongCountAsync(query), await AsyncExecuter.ToListAsync(query.Skip(page.SkipCount).Take(page.MaxResultCount)));

}
