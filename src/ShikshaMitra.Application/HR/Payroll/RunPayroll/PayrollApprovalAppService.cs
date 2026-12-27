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
public class PayrollApprovalAppService(PayrollApprovalAccess access)
	: ApplicationService, IPayrollApprovalAppService
{
	// Settings reads do not need the submission, issuance or notification services.
	private PayrollApprovalSettingsWorkflow Settings => LazyServiceProvider.LazyGetRequiredService<PayrollApprovalSettingsWorkflow>();
	private PayrollSubmissionReader Reader => LazyServiceProvider.LazyGetRequiredService<PayrollSubmissionReader>();
	private PayrollReturnRosterReader ReturnRoster => LazyServiceProvider.LazyGetRequiredService<PayrollReturnRosterReader>();
	private PayrollSubmissionHistory History => LazyServiceProvider.LazyGetRequiredService<PayrollSubmissionHistory>();
	private PayrollSubmissionCreator Creator => LazyServiceProvider.LazyGetRequiredService<PayrollSubmissionCreator>();
	private PayrollSubmissionWorkflow Submissions => LazyServiceProvider.LazyGetRequiredService<PayrollSubmissionWorkflow>();

	[Authorize(Permission.View)]
	public virtual Task<PayrollApprovalSettingsDto> GetSettingsAsync() => Settings.GetAsync();

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<List<PayrollApproverDto>> GetApproversAsync(string? search) => access.GetApproversAsync(search);

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<PayrollApprovalSettingsDto> ConfigureWorkflowAsync(ConfigurePayrollWorkflowCommand command) =>
		Settings.ConfigureWorkflowAsync(command);

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<PayrollApprovalSettingsDto> ConfigureAsync(ConfigurePayrollApprovalCommand command) =>
		Settings.ConfigureAsync(command);

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<PayrollSectionOptionsDto> GetSectionOptionsAsync() => Settings.GetSectionOptionsAsync();

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<List<PayrollApproverDto>> GetSectionReviewersAsync(Guid stageId, Guid roleId) =>
		access.GetSectionReviewersAsync(stageId, roleId);

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<PayrollApprovalSettingsDto> ConfigureSectionsAsync(ConfigurePayrollSectionsCommand command) =>
		Settings.ConfigureSectionsAsync(command);

	[Authorize(Permission.View), Authorize(Permission.ManageWorkflow)]
	public virtual Task<PayrollApprovalSettingsDto> ChangeModeAsync(string action, PayrollApprovalSettingsCommand command) =>
		Settings.ChangeModeAsync(action, command);

	[Authorize(Permission.View)]
	public virtual async Task<PayrollSubmissionSummaryDto> GetSummaryAsync(PayrollPreviewMonthInput input)
	{
		if (!await access.CanAsync(access.ActorId, Permission.View)) throw new AbpAuthorizationException();
		return await History.GetSummaryAsync(input);
	}

	public virtual async Task<List<PayrollSubmissionDto>> GetListAsync(PayrollPreviewMonthInput input)
	{
		await EnsureSubmissionAccessAsync();
		return await History.GetListAsync(input);
	}

	public virtual async Task<PayrollSubmissionPageDto> GetPageAsync(PayrollSubmissionPageInput input)
	{
		await EnsureSubmissionAccessAsync();
		return await History.GetPageAsync(input);
	}

	public virtual async Task<PayrollReturnRosterDto> GetReturnRosterAsync(Guid id, int version)
	{
		await EnsureSubmissionAccessAsync();
		return await ReturnRoster.GetAsync(id, version);
	}

	public virtual async Task<PayrollSubmissionStaffPageDto> GetStaffPageAsync(Guid id, PayrollSubmissionStaffInput input)
	{
		await EnsureSubmissionAccessAsync();
		return await Reader.GetStaffPageAsync(id, input);
	}

	public virtual async Task<PayrollSubmissionDetailDto> GetAsync(Guid id)
	{
		await EnsureSubmissionAccessAsync();
		return await Reader.GetAsync(id);
	}

	public virtual async Task<List<PayrollUndecidedLeaveDto>> GetUndecidedLeaveAsync(Guid id)
	{
		await EnsureSubmissionAccessAsync();
		return await Reader.GetUndecidedLeaveAsync(id);
	}

	[Authorize(Permission.View), Authorize(Permission.Submit)]
	public virtual Task<PayrollSubmissionDto> SubmitAsync(SubmitPayrollCommand command) => Creator.SubmitAsync(command);

	[Authorize(Permission.View), Authorize(Permission.Submit)]
	public virtual Task<List<PayrollSectionAssignmentOptionDto>> GetSectionAssignmentsAsync(PayrollSectionAssignmentInput input) =>
		Settings.GetSectionAssignmentsAsync(input);

	[Authorize(Permission.View), Authorize(Permission.Submit)]
	public virtual Task<List<PayrollSubmissionDto>> SubmitSectionsAsync(SubmitPayrollCommand command) =>
		Creator.SubmitSectionsAsync(command);

	public virtual async Task<PayrollSubmissionDto> ResolveAsync(Guid id, string action, ResolvePayrollSubmissionCommand command)
	{
		await EnsureSubmissionAccessAsync();
		return await Submissions.ResolveAsync(id, action, command);
	}

	private async Task EnsureSubmissionAccessAsync()
	{
		if (!await access.CanAsync(access.ActorId, Permission.View) && !await access.CanAsync(access.ActorId, Permission.ReviewSection))
			throw new AbpAuthorizationException();
	}
}
