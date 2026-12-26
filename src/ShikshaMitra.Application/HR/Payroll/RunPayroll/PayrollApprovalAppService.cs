using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

[RemoteService(false)]
[Authorize]
public class PayrollApprovalAppService(PayrollApprovalSettingsWorkflow settings, PayrollSubmissionWorkflow submissions, PayrollApprovalAccess access)
	: ApplicationService, IPayrollApprovalAppService
{
	[Authorize(Permission.View)]
	public virtual Task<PayrollApprovalSettingsDto> GetSettingsAsync() => settings.GetAsync();

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<List<PayrollApproverDto>> GetApproversAsync(string? search) => access.GetApproversAsync(search);

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<PayrollApprovalSettingsDto> ConfigureWorkflowAsync(ConfigurePayrollWorkflowCommand command) =>
		settings.ConfigureWorkflowAsync(command);

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<PayrollApprovalSettingsDto> ConfigureAsync(ConfigurePayrollApprovalCommand command) =>
		settings.ConfigureAsync(command);

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<PayrollSectionOptionsDto> GetSectionOptionsAsync() => settings.GetSectionOptionsAsync();

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<List<PayrollApproverDto>> GetSectionReviewersAsync(Guid stageId, Guid roleId) =>
		access.GetSectionReviewersAsync(stageId, roleId);

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<PayrollApprovalSettingsDto> ConfigureSectionsAsync(ConfigurePayrollSectionsCommand command) =>
		settings.ConfigureSectionsAsync(command);

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<PayrollApprovalSettingsDto> ChangeModeAsync(string action, PayrollApprovalSettingsCommand command) =>
		settings.ChangeModeAsync(action, command);

	public virtual async Task<List<PayrollSubmissionDto>> GetListAsync(PayrollPreviewMonthInput input)
	{
		await EnsureSubmissionAccessAsync();
		return await submissions.GetListAsync(input);
	}

	public virtual async Task<PayrollSubmissionDetailDto> GetAsync(Guid id)
	{
		await EnsureSubmissionAccessAsync();
		return await submissions.GetAsync(id);
	}

	public virtual async Task<List<PayrollUndecidedLeaveDto>> GetUndecidedLeaveAsync(Guid id)
	{
		await EnsureSubmissionAccessAsync();
		return await submissions.GetUndecidedLeaveAsync(id);
	}

	[Authorize(Permission.View), Authorize(Permission.Submit)]
	public virtual Task<PayrollSubmissionDto> SubmitAsync(SubmitPayrollCommand command) => submissions.SubmitAsync(command);

	[Authorize(Permission.View), Authorize(Permission.Submit)]
	public virtual Task<List<PayrollSectionAssignmentOptionDto>> GetSectionAssignmentsAsync(PayrollSectionAssignmentInput input) =>
		settings.GetSectionAssignmentsAsync(input);

	[Authorize(Permission.View), Authorize(Permission.Submit)]
	public virtual Task<List<PayrollSubmissionDto>> SubmitSectionsAsync(SubmitPayrollCommand command) =>
		submissions.SubmitSectionsAsync(command);

	public virtual async Task<PayrollSubmissionDto> ResolveAsync(Guid id, string action, ResolvePayrollSubmissionCommand command)
	{
		await EnsureSubmissionAccessAsync();
		return await submissions.ResolveAsync(id, action, command);
	}

	private async Task EnsureSubmissionAccessAsync()
	{
		if (!await access.CanAsync(access.ActorId, Permission.View) && !await access.CanAsync(access.ActorId, Permission.ReviewSection))
			throw new AbpAuthorizationException();
	}
}
