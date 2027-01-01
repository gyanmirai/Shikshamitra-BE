using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.AttendanceAndLeaves;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/leave-management/year-end-settlements")]
[Authorize]
public class LeaveYearEndSettlementController(
	ILeaveYearEndSettlementAppService appService) : AbpControllerBase
{
	[HttpGet]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.View)]
	[ProducesResponseType(typeof(List<LeaveYearEndSettlementRunDto>), StatusCodes.Status200OK)]
	public Task<List<LeaveYearEndSettlementRunDto>> GetListAsync(
		[FromQuery, Required] Guid academicYearId) =>
		appService.GetListAsync(new LeaveYearEndSettlementListRequest { AcademicYearId = academicYearId });

	[HttpGet("page")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.View)]
	[ProducesResponseType(typeof(LeaveYearEndSettlementRunDto), StatusCodes.Status200OK)]
	public async Task<IActionResult> GetPageAsync([FromQuery] LeaveYearEndSettlementPageRequest input) =>
		new JsonResult(await appService.GetPageAsync(input));

	[HttpGet("{runId:guid}")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.View)]
	[ProducesResponseType(typeof(LeaveYearEndSettlementRunDto), StatusCodes.Status200OK)]
	public Task<LeaveYearEndSettlementRunDto> GetAsync([FromRoute] Guid runId) =>
		appService.GetAsync(runId);

	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	[HttpGet("{runId:guid}/export")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.View)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Reports.Export)]
	public Task<List<LeaveYearEndSettlementItemDto>> GetExportAsync(
		[FromRoute] Guid runId, [FromQuery] LeaveYearEndSettlementRowsRequest input) =>
		appService.GetExportAsync(runId, input);

	[HttpPost("preview")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.LeaveManagement_SettingLeavePolicy.Edit)]
	[ProducesResponseType(typeof(LeaveYearEndSettlementRunDto), StatusCodes.Status200OK)]
	public Task<LeaveYearEndSettlementRunDto> PreviewAsync(
		[FromBody] LeaveYearEndSettlementPreviewRequest input,
		[FromQuery] bool summaryOnly = false) =>
		appService.PreviewAsync(input, summaryOnly);

	[HttpPost("{runId:guid}/finalize")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	[ProducesResponseType(typeof(LeaveYearEndSettlementRunDto), StatusCodes.Status200OK)]
	public Task<LeaveYearEndSettlementRunDto> FinalizeAsync(
		[FromRoute] Guid runId,
		[FromBody] LeaveYearEndSettlementFinalizeRequest input,
		[FromQuery] bool summaryOnly = false) =>
		appService.FinalizeAsync(runId, input, summaryOnly);
}
