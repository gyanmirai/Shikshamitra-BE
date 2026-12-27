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

public partial class TeacherPerformancePilotAppService
{
	public async Task<TeacherPilotCommandResult> StartAsync(TeacherPilotCommand input)
	{
		var actor = await access.GetActorAsync(writing: true);
		actor.RequireWritable();
		if (actor.EmployeeId is not Guid employee ||
			!(actor.Coaching && actor.Can(Permissions.GrowthSelf) ||
				actor.Cpd && actor.Can(Permissions.CpdSelf) && !await access.HasSchoolCpdPeriodsAsync(actor.TenantId)))
			throw new AbpAuthorizationException();
		var year = await CurrentYearAsync(actor) ?? throw new BusinessException(TeacherPilotErrors.Conflict);
		await access.RequireStaffAsync(actor, year.Id, employee);
		var replay = await ReplayAsync(actor, "start", year.Id, input);
		if (replay is not null) return replay;
		if (input.ExpectedRevision != 0) throw new BusinessException(TeacherPilotErrors.Conflict);

		var cohort = await FindCohortAsync(actor);
		if (cohort == null)
		{
			var starts = DateOnly.FromDateTime(year.StartDate);
			var ends = DateOnly.FromDateTime(year.EndDate);
			cohort = new TeacherPilotCohort(GuidGenerator.Create(), actor.TenantId);
			cohort.Configure(year.Id, "Staff development", starts, ends, starts, ends, null, null,
				"Internal development record", null, false);
			cohort.RegisterEnrollment();
			await cohorts.InsertAsync(cohort, autoSave: true);
		}
		else
		{
			if (await members.Value.AnyAsync(x => x.TenantId == actor.TenantId &&
				x.CohortId == cohort.Id && x.TeacherEmployeeId == employee))
				throw new BusinessException(TeacherPilotErrors.Conflict);
			cohort.RegisterEnrollment();
			await cohorts.UpdateAsync(cohort, autoSave: true);
		}
		var member = new TeacherPilotMember(GuidGenerator.Create(), actor.TenantId, cohort, employee, null);
		await members.Value.InsertAsync(member);
		return await RecordAsync(actor, cohort, member, "start", year.Id, input);
	}

	public async Task<TeacherPilotCommandResult> SaveCohortAsync(TeacherPilotCohortInput input)
	{
		var actor = await SetupActorAsync(writing: true);
		var replay = await ReplayAsync(actor, "cohort", null, input);
		if (replay is not null) return replay;

		var year = await CurrentYearAsync(actor);
		if (year is null || year.Id != input.AcademicYearId || input.StartsOn < DateOnly.FromDateTime(year.StartDate) ||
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
			input.WorksheetOfficerUserId, !creating && await members.Value.AnyAsync(x => x.TenantId == actor.TenantId && x.CohortId == cohort.Id));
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
		if (await members.Value.AnyAsync(x => x.TenantId == actor.TenantId && x.CohortId == cohort.Id && x.TeacherEmployeeId == input.TeacherEmployeeId))
			throw new BusinessException(TeacherPilotErrors.Conflict);
		var member = new TeacherPilotMember(GuidGenerator.Create(), actor.TenantId, cohort, input.TeacherEmployeeId, input.MentorEmployeeId);
		cohort.RegisterEnrollment();
		await cohorts.UpdateAsync(cohort, autoSave: true);
		await members.Value.InsertAsync(member);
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
		await members.Value.UpdateAsync(member);
		var plan = await FindPlanAsync(actor, memberId);
		if (plan is { ObservationShared: false, FollowUpDueOn: not null })
		{
			plan.ForgetUnsharedObservation();
			await plans.Value.UpdateAsync(plan);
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
		await members.Value.UpdateAsync(member);
		return await RecordAsync(actor, cohort, member, "close-member", memberId, input);
	}
}
