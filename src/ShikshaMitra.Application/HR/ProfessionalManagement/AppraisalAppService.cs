using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;

namespace ShikshaMitra.HR.ProfessionalManagement;

[Authorize, RemoteService(false), DisableAuditing, UnitOfWork(true)]
public partial class AppraisalAppService(AppraisalAccess access, IRepository<AcademicYear, Guid> years,
	IRepository<Employee, Guid> employees, IRepository<AppraisalCycle, Guid> cycles,
	IRepository<StaffAppraisal, Guid> reviews) : ApplicationService, IAppraisalAppService
{
	private DateTimeOffset UtcNow => new(Clock.Now.ToUniversalTime());

	public async Task<IReadOnlyList<AppraisalYearDto>> GetYearsAsync()
	{
		var actor = await access.GetActorAsync();
		return await AsyncExecuter.ToListAsync((await years.GetQueryableAsync()).Where(x => x.TenantId == actor.TenantId)
			.OrderByDescending(x => x.StartDate).ThenBy(x => x.Id).Take(100)
			.Select(x => new AppraisalYearDto(x.Id, x.Name, DateOnly.FromDateTime(x.StartDate), DateOnly.FromDateTime(x.EndDate))));
	}

	public async Task<PagedResultDto<AppraisalStaffDto>> GetStaffAsync(AppraisalListInput input)
	{
		var actor = await access.GetActorAsync();
		actor.Require(Permissions.Manage);
		if (!await years.AnyAsync(y => y.Id == input.AcademicYearId && y.TenantId == actor.TenantId))
			throw new AbpAuthorizationException();
		var staff = await access.ScopedEmployeesAsync(actor, input.AcademicYearId);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var term = input.Search.Trim().ToUpperInvariant();
			staff = staff.Where(e => e.EmployeeCode.ToUpper().Contains(term) ||
				((e.FirstName ?? "") + " " + (e.LastName ?? "")).ToUpper().Contains(term));
		}
		var count = await AsyncExecuter.CountAsync(staff);
		var items = await AsyncExecuter.ToListAsync(staff.OrderBy(e => e.FirstName).ThenBy(e => e.LastName).ThenBy(e => e.Id)
			.Skip(input.SkipCount).Take(input.MaxResultCount)
			.Select(e => new AppraisalStaffDto(e.Id, e.UserId!.Value, (e.FirstName ?? "") + " " + (e.LastName ?? ""), e.EmployeeCode)));
		return new(count, items);
	}

	public async Task<AppraisalResultDto> LaunchAsync(AppraisalCycleInput input)
	{
		var actor = await access.GetActorAsync();
		actor.Require(Permissions.Manage);
		var year = await years.FindAsync(y => y.TenantId == actor.TenantId && y.Id == input.AcademicYearId);
		if (year is null || input.StartsOn < DateOnly.FromDateTime(year.StartDate) || input.EndsOn > DateOnly.FromDateTime(year.EndDate) ||
			input.Assignments is not { Length: >= 1 and <= 100 } || input.Assignments.Any(a => a is null) ||
			input.Assignments.Select(a => a.EmployeeId).Distinct().Count() != input.Assignments.Length)
			throw new BusinessException(AppraisalErrors.InvalidInput);

		var cycle = new AppraisalCycle(GuidGenerator.Create(), actor.TenantId, year.Id, input.Name, input.StartsOn, input.EndsOn, input.Criteria);
		if (input.Assignments.Any(a => a.Contributors is { Length: > 8 } || a.Contributors?.Any(c => c is null) == true))
			throw new BusinessException(AppraisalErrors.InvalidInput);
		var pairs = input.Assignments.Concat(input.Assignments.SelectMany(a => (a.Contributors ?? [])
			.Select(c => new AppraisalAssignmentInput(a.EmployeeId, c.EmployeeId)))).ToArray();
		var users = await access.RequirePairsAsync(actor, year.Id, pairs);
		if (await cycles.AnyAsync(c => c.TenantId == actor.TenantId && c.AcademicYearId == year.Id && c.Name == cycle.Name))
			throw new BusinessException(AppraisalErrors.Conflict);
		var launchedAt = UtcNow;
		var rows = input.Assignments.Select(a => new StaffAppraisal(GuidGenerator.Create(), cycle, a.EmployeeId,
			a.ReviewerId, users[a.EmployeeId], users[a.ReviewerId], actor.UserId, launchedAt, input.ApprovalLevels,
			a.Contributors?.Select(c => new AppraisalInvitation(c.EmployeeId, users[c.EmployeeId], c.Relationship)).ToArray())).ToList();
		try
		{
			await cycles.InsertAsync(cycle, autoSave: true);
		}
		catch (Exception ex) when (ex.GetBaseException() is DbException { SqlState: "23505" })
		{
			throw new BusinessException(AppraisalErrors.Conflict, innerException: ex);
		}
		await reviews.InsertManyAsync(rows);
		return new(cycle.Id);
	}

	public async Task<AppraisalResultDto> ReassignAsync(Guid id, AppraisalReassignmentInput input)
	{
		var actor = await access.GetActorAsync();
		actor.Require(Permissions.Manage);
		var row = await LoadAsync(actor, id);
		if (!row.IsManager) throw new AbpAuthorizationException();
		var users = await access.RequirePairsAsync(actor, row.Cycle.AcademicYearId, [new(row.Review.EmployeeId, input.ReviewerId)]);
		row.Review.Reassign(UtcNow, actor.UserId, input.ExpectedRevision, input.ReviewerId, users[input.ReviewerId], input.Reason);
		await reviews.UpdateAsync(row.Review);
		return new(id);
	}

	public Task<AppraisalResultDto> ReflectAsync(Guid id, AppraisalReflectionInput input) =>
		ApplyAsync(id, Permissions.Self, row => row.IsSubject,
			(row, userId) => row.Review.Reflect(UtcNow, userId, input.ExpectedRevision, input.Reflection));

	public Task<AppraisalResultDto> ReviewAsync(Guid id, AppraisalReviewInput input) =>
		ApplyAsync(id, Permissions.Review, row => row.IsReviewer,
			(row, userId) => row.Review.Review(UtcNow, userId, input.ExpectedRevision, row.Cycle, input.Ratings, input.Feedback, input.DevelopmentPlan, input.ImprovementPlan));

	public Task<AppraisalResultDto> ApproveAsync(Guid id, AppraisalApprovalInput input) =>
		ApplyAsync(id, Permissions.Manage, row => row.IsManager && !row.HasApproved,
			(row, userId) => row.Review.Approve(UtcNow, userId, input.ExpectedRevision, input.Note));

	public async Task<AppraisalResultDto> ContributeAsync(Guid id, AppraisalContributionInput input)
	{
		var actor = await access.GetActorAsync();
		actor.Require(Permissions.Review);
		var row = await LoadAsync(actor, id);
		if (!row.IsContributor) throw new AbpAuthorizationException();
		row.Review.Contribute(UtcNow, actor.UserId, actor.EmployeeId, input.ExpectedRevision, input.Strengths, input.Suggestions);
		await reviews.UpdateAsync(row.Review);
		return new(id);
	}

	public async Task<AppraisalResultDto> FollowUpAsync(Guid id, AppraisalFollowUpInput input)
	{
		var actor = await access.GetActorAsync();
		var row = await LoadAsync(actor, id);
		if (!row.IsManager && !row.IsReviewer) throw new AbpAuthorizationException();
		row.Review.FollowUp(UtcNow, actor.UserId, input.ExpectedRevision, input.Note,
			input.Completed ?? throw new BusinessException(AppraisalErrors.InvalidInput), input.NextDate);
		await reviews.UpdateAsync(row.Review);
		return new(id);
	}

	public Task<AppraisalResultDto> PublishAsync(Guid id, AppraisalCommand input) =>
		ApplyAsync(id, Permissions.Manage, row => row.IsManager && !row.HasApproved,
			(row, userId) => row.Review.Publish(UtcNow, userId, input.ExpectedRevision));

	public Task<AppraisalResultDto> RespondAsync(Guid id, AppraisalResponseInput input) =>
		ApplyAsync(id, Permissions.Self, row => row.IsSubject,
			(row, userId) => row.Review.Respond(UtcNow, userId, input.ExpectedRevision,
				input.Dispute ?? throw new BusinessException(AppraisalErrors.InvalidInput), input.Response));

	public Task<AppraisalResultDto> ResolveAsync(Guid id, AppraisalResolutionInput input) =>
		ApplyAsync(id, Permissions.Resolve, row => row.IsResolver,
			(row, userId) => row.Review.Resolve(UtcNow, userId, input.ExpectedRevision, row.Cycle, input.Resolution, input.Ratings));

	private async Task<AppraisalResultDto> ApplyAsync(Guid id, string grant, Func<ReviewRow, bool> allowed,
		Action<ReviewRow, Guid> apply)
	{
		var actor = await access.GetActorAsync();
		actor.Require(grant);
		var row = await LoadAsync(actor, id);
		if (!allowed(row)) throw new AbpAuthorizationException();
		apply(row, actor.UserId);
		await reviews.UpdateAsync(row.Review);
		return new(id);
	}
}
