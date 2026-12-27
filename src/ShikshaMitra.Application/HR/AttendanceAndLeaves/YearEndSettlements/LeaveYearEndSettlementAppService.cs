using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

[RemoteService(false)]
public class LeaveYearEndSettlementAppService(
	LeaveSettlementReader reader,
	HrUserScopeAccessService userScopeService) : ApplicationService, ILeaveYearEndSettlementAppService
{
	private LeaveYearEndSettlementWorkflow Workflow => LazyServiceProvider.LazyGetRequiredService<LeaveYearEndSettlementWorkflow>();

	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.View)]
	public async Task<List<LeaveYearEndSettlementRunDto>> GetListAsync(LeaveYearEndSettlementListRequest input)
	{
		await EnsureSchoolWideAccessAsync();
		return await reader.GetListAsync(input.AcademicYearId);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.View)]
	public async Task<LeaveYearEndSettlementRunDto> GetAsync(Guid runId)
	{
		await EnsureSchoolWideAccessAsync();
		return await reader.GetAsync(runId);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.View)]
	public async Task<LeaveYearEndSettlementRunDto?> GetPageAsync(LeaveYearEndSettlementPageRequest input)
	{
		await EnsureSchoolWideAccessAsync();
		return await reader.GetPageAsync(input);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.View)]
	public async Task<List<LeaveYearEndSettlementItemDto>> GetExportAsync(
		Guid runId, LeaveYearEndSettlementRowsRequest input)
	{
		await EnsureSchoolWideAccessAsync();
		return await reader.GetExportAsync(runId, input);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.Edit)]
	public async Task<LeaveYearEndSettlementRunDto> PreviewAsync(LeaveYearEndSettlementPreviewRequest input, bool summaryOnly = false)
	{
		await EnsureSchoolWideAccessAsync();
		return await Workflow.PreviewAsync(input.AcademicYearId, summaryOnly);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public async Task<LeaveYearEndSettlementRunDto> FinalizeAsync(Guid runId, LeaveYearEndSettlementFinalizeRequest input, bool summaryOnly = false)
	{
		await EnsureSchoolWideAccessAsync();
		return await Workflow.FinalizeAsync(runId, input.ReviewToken, summaryOnly);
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
