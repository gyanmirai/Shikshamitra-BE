using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.TeacherPerformancePilot;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class TeacherPerformancePilotAppService
{
	public async Task<PagedResultDto<TeacherPilotGrowthDto>> GetGrowthAsync(TeacherPilotPageInput page)
	{
		var actor = await access.GetActorAsync();
		actor.RequireLane(coaching: true);
		var canSelf = actor.Can(Permissions.GrowthSelf);
		var canMentor = actor.Can(Permissions.GrowthMentor);
		if ((!canSelf && !canMentor) || !actor.EmployeeId.HasValue) throw new AbpAuthorizationException();
		var cohort = await FindCohortAsync(actor);
		if (cohort is null) return new(0, []);
		var staff = await access.ScopedEmployeesAsync(actor, cohort.AcademicYearId);
		var actorId = actor.EmployeeId.Value;
		if (!await AsyncExecuter.AnyAsync(staff.Where(x => x.Id == actorId))) throw new AbpAuthorizationException();

		var query = from member in await ScopedMembersAsync(actor, cohort)
					where (canSelf && member.TeacherEmployeeId == actorId) ||
						(canMentor && !member.Closed && member.MentorEmployeeId == actorId)
					join teacher in staff on member.TeacherEmployeeId equals teacher.Id
					join goal in (await plans.Value.GetQueryableAsync()).Where(x => x.TenantId == actor.TenantId)
						on member.Id equals goal.MemberId into goals
					from goal in goals.DefaultIfEmpty()
					let own = member.TeacherEmployeeId == actorId
					let observation = goal != null && (own ? goal.ObservationShared : goal.ObservationMentorRevision == member.MentorRevision)
					let handover = goal != null && goal.HandoverMentorRevision == member.MentorRevision
					orderby teacher.FirstName, teacher.LastName, member.Id
					select new TeacherPilotGrowthDto(member.Id, (teacher.FirstName ?? "") + " " + (teacher.LastName ?? ""),
						goal == null ? 0 : goal.Revision, member.MentorRevision, own, member.Closed,
						goal == null ? null : goal.Status, member.GoalPrompt, member.GujaratiPrompt,
						goal == null ? null : goal.Goal, goal == null ? null : goal.Action,
						goal == null ? null : goal.Support, goal == null ? null : goal.DueOn,
						observation ? goal!.ObservationContext : null, observation ? goal!.Strength : null,
						observation ? goal!.NextAction : null, observation ? goal!.FollowUpDueOn : null,
						goal != null && goal.ObservationShared, observation && goal!.ObservationShared ? goal.TeacherContext : null,
						handover ? goal!.Handover : null,
						goal != null && goal.ObservationShared && goal.ObservationMentorRevision != member.MentorRevision && !handover,
						goal != null && (own || goal.FollowUpMentorRevision == member.MentorRevision) ? goal.FollowedUpOn : null,
						goal != null && (own || goal.FollowUpMentorRevision == member.MentorRevision) ? goal.FollowUp : null,
						goal != null && own ? goal.ClosureReason : null, member.MentorEmployeeId == null);
		return await PageAsync(query, page);
	}

	public async Task<TeacherPilotCommandResult> ChangeGrowthAsync(Guid memberId, TeacherGrowthInput input)
	{
		var actor = await access.GetActorAsync(writing: true);
		actor.RequireLane(coaching: true, writing: true);
		var cohort = await GetRequiredCohortAsync(actor);
		var member = await FindMemberAsync(actor, cohort, memberId);
		if (!actor.EmployeeId.HasValue) throw new AbpAuthorizationException();
		await access.RequireStaffAsync(actor, cohort.AcademicYearId, actor.EmployeeId.Value);
		var own = actor.EmployeeId == member.TeacherEmployeeId && actor.Can(Permissions.GrowthSelf);
		var mentor = actor.EmployeeId == member.MentorEmployeeId && actor.Can(Permissions.GrowthMentor);
		if (!AllowedGrowthOperation(input.Operation, own, mentor) || member.Closed)
			throw new AbpAuthorizationException();
		var replay = await ReplayAsync(actor, "growth", memberId, input);
		if (replay is not null) return replay;
		var today = await schoolClock.TodayAsync();
		if (today < cohort.StartsOn || today > cohort.EndsOn)
			throw new BusinessException(TeacherPilotErrors.Conflict);
		if ((mentor || input.Operation == TeacherGrowthOperation.Handover) && input.MentorRevision != member.MentorRevision)
			throw new BusinessException(TeacherPilotErrors.Conflict);

		var goal = await FindPlanAsync(actor, memberId);
		var creating = goal is null;
		if (creating && input.Operation != TeacherGrowthOperation.Propose)
			throw new EntityNotFoundException(typeof(TeacherGrowthPlan));
		goal ??= new TeacherGrowthPlan(GuidGenerator.Create(), actor.TenantId, memberId);
		goal.Expect(input.ExpectedRevision);
		if (mentor && input.Operation == TeacherGrowthOperation.FollowUp &&
			goal.ObservationMentorRevision != member.MentorRevision && goal.HandoverMentorRevision != member.MentorRevision)
			throw new AbpAuthorizationException();

		var validatesDate = input.Operation is TeacherGrowthOperation.Propose or TeacherGrowthOperation.DraftObservation or TeacherGrowthOperation.FollowUp;
		if (validatesDate && (input.Date is null || input.Date < cohort.StartsOn || input.Date > cohort.EndsOn ||
			(input.Operation == TeacherGrowthOperation.FollowUp && input.Date > today)))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);

		switch (input.Operation)
		{
			case TeacherGrowthOperation.Propose:
				goal.Propose(input.Text, input.Action, input.Support, input.Date!.Value);
				if (!member.MentorEmployeeId.HasValue) goal.Agree();
				break;
			case TeacherGrowthOperation.Agree: goal.Agree(); break;
			case TeacherGrowthOperation.DraftObservation: goal.DraftObservation(member.MentorRevision, input.Text, input.Support, input.Action, input.Date!.Value); break;
			case TeacherGrowthOperation.ShareObservation: goal.ShareObservation(member.MentorRevision); break;
			case TeacherGrowthOperation.TeacherContext: goal.RecordTeacherContext(input.Text); break;
			case TeacherGrowthOperation.Handover: goal.ShareHandover(member.MentorRevision, input.Text); break;
			case TeacherGrowthOperation.FollowUp: goal.RecordFollowUp(member.MentorRevision, input.Date!.Value, input.Text, !member.MentorEmployeeId.HasValue); break;
			case TeacherGrowthOperation.Complete: goal.Close(defer: false, input.Text); break;
			case TeacherGrowthOperation.Defer: goal.Close(defer: true, input.Text); break;
			default: throw new BusinessException(TeacherPilotErrors.InvalidInput);
		}

		await LockMembershipAsync(member);
		if (creating) await plans.Value.InsertAsync(goal);
		else await plans.Value.UpdateAsync(goal);
		return await RecordAsync(actor, cohort, goal, "growth", memberId, input);
	}

	private static bool AllowedGrowthOperation(TeacherGrowthOperation operation, bool teacher, bool mentor) =>
		operation switch
		{
			TeacherGrowthOperation.Propose or TeacherGrowthOperation.TeacherContext or TeacherGrowthOperation.Handover or
				TeacherGrowthOperation.Complete or TeacherGrowthOperation.Defer => teacher,
			TeacherGrowthOperation.Agree or TeacherGrowthOperation.DraftObservation or TeacherGrowthOperation.ShareObservation => mentor,
			TeacherGrowthOperation.FollowUp => teacher || mentor,
			_ => false
		};
}
