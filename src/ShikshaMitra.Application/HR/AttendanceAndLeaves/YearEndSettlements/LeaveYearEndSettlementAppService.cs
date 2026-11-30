using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

[RemoteService(false)]
public class LeaveYearEndSettlementAppService(
	LeaveYearEndSettlementWorkflow workflow,
	IUserScopeService userScopeService) : ApplicationService, ILeaveYearEndSettlementAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.View)]
	public async Task<List<LeaveYearEndSettlementRunDto>> GetListAsync(LeaveYearEndSettlementListRequest input)
	{
		await EnsureSchoolWideAccessAsync();
		return await workflow.GetListAsync(input.AcademicYearId);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.View)]
	public async Task<LeaveYearEndSettlementRunDto> GetAsync(Guid runId)
	{
		await EnsureSchoolWideAccessAsync();
		return await workflow.GetAsync(runId);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.Edit)]
	public async Task<LeaveYearEndSettlementRunDto> PreviewAsync(LeaveYearEndSettlementPreviewRequest input)
	{
		await EnsureSchoolWideAccessAsync();
		return await workflow.PreviewAsync(input.AcademicYearId);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public async Task<LeaveYearEndSettlementRunDto> FinalizeAsync(Guid runId, LeaveYearEndSettlementFinalizeRequest input)
	{
		await EnsureSchoolWideAccessAsync();
		return await workflow.FinalizeAsync(runId, input.ReviewToken);
	}

	private async Task EnsureSchoolWideAccessAsync()
	{
		if (CurrentTenant.Id is Guid tenantId && CurrentUser.Id is Guid userId)
		{
			var scope = await userScopeService.GetUserScopeAsync(userId);
			if (scope.TenantId == tenantId && HrUserScopeAccess.HasHrWideAccess(scope))
				return;
		}

		throw new BusinessException(HRErrorCodes.LeaveYearEndSettlementScopeRequired);
	}
}
