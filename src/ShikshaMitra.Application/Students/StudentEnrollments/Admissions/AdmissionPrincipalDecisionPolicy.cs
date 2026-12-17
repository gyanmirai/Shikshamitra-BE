using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal sealed class AdmissionPrincipalDecisionPolicy(
	IRepository<AdmissionWorkflowStageDefinition, Guid> definitions,
	IdentityUserManager users,
	ICurrentTenant tenant,
	ICurrentUser actor) : ITransientDependency
{
	public static bool RequiresPrincipal(IReadOnlyCollection<AdmissionWorkflowStageDefinition> definitions) =>
		definitions.Any(stage => stage.StageType == AdmissionWorkflowStageType.Approval && !stage.IsTerminalStage) &&
		definitions.Any(stage => stage.StageType == AdmissionWorkflowStageType.Approval && stage.IsTerminalStage);

	public async Task<bool> RequiresPrincipalAsync(Guid workflowId) => RequiresPrincipal(
		await definitions.GetListAsync(stage => stage.WorkflowDefinitionId == workflowId &&
			stage.StageType == AdmissionWorkflowStageType.Approval));

	public async Task<bool> IsPrincipalAsync()
	{
		if (actor.Id is not Guid actorId || tenant.Id == null) return false;
		var user = await users.FindByIdAsync(actorId.ToString());
		return user is { IsActive: true } && user.TenantId == tenant.Id && await users.IsInRoleAsync(user, "Principal");
	}

	public async Task EnsurePrincipalAsync()
	{
		if (!await IsPrincipalAsync())
			throw new AbpAuthorizationException("Only a Principal can make the final decision for this admission.");
	}
}
