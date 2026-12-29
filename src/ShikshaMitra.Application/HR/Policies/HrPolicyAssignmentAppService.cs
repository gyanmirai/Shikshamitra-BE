using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Policies;

[RemoteService(false)]
[Authorize]
public class HrPolicyAssignmentAppService(
	HrPolicyAssignmentReader reader,
	Lazy<HrPolicyAssignmentWorkflow> workflow)
	: ApplicationService, IHrPolicyAssignmentAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.View)]
	public Task<PagedResultDto<HrPolicyAssignmentDto>> GetListAsync(PolicyListRequestDto input) =>
		reader.GetListAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.View)]
	public Task<HrPolicyAssignmentDto> GetAsync(Guid id) =>
		reader.GetAsync(id);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.Assign)]
	public Task<HrPolicyAssignmentDto> CreateAsync(CreateUpdateHrPolicyAssignmentDto input) =>
		workflow.Value.CreateAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.Assign)]
	public Task<HrPolicyAssignmentDto> UpdateAsync(Guid id, CreateUpdateHrPolicyAssignmentDto input) =>
		workflow.Value.UpdateAsync(id, input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.Assign)]
	public Task<HrPolicyAssignmentDto> UpsertEmployeeOverrideAsync(UpsertEmployeePolicyOverrideDto input) =>
		workflow.Value.UpsertEmployeeOverrideAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.Assign)]
	public Task DisableEmployeeOverrideAsync(DisableEmployeePolicyOverrideDto input) =>
		workflow.Value.DisableEmployeeOverrideAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.PreviewImpact)]
	public Task<HrPolicyImpactPreviewDto> PreviewImpactAsync(HrPolicyAssignmentImpactPreviewRequestDto input) =>
		workflow.Value.PreviewImpactAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.Assign)]
	public Task DeleteAsync(Guid id) =>
		workflow.Value.DeleteAsync(id);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.View)]
	public Task<EffectiveEmployeePoliciesDto> GetEffectivePoliciesAsync(Guid employeeId, DateTime date) =>
		reader.GetEffectivePoliciesAsync(employeeId, date);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.View)]
	public Task<EffectiveEmployeePoliciesDto> GetPreviewAsync(PolicyAssignmentPreviewRequestDto input) =>
		reader.GetPreviewAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Policies.PreviewImpact)]
	public Task<PolicyAssignmentResolutionPreviewDto> PreviewResolutionAsync(PolicyAssignmentResolutionPreviewRequestDto input) =>
		reader.PreviewResolutionAsync(input);
}