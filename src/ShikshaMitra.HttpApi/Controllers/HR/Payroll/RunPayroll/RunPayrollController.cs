using System.ComponentModel.DataAnnotations;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Payroll.RunPayroll;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/payroll/run")]
[Authorize]
public class RunPayrollController : AbpControllerBase
{
	private readonly IRunPayrollAppService _runPayrollAppService;

	public RunPayrollController(IRunPayrollAppService runPayrollAppService)
	{
		_runPayrollAppService = runPayrollAppService;
	}

	[NonAction]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View)]
	[ProducesResponseType(typeof(RunPayrollReadinessSummary), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public virtual async Task<RunPayrollReadinessSummary> GetReadinessAsync(
		[FromQuery, Required] string month,
		[FromQuery] Guid? academicYearId = null)
	{
		return await _runPayrollAppService.GetReadinessAsync(month, academicYearId);
	}

	[NonAction]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View)]
	[ProducesResponseType(typeof(RunPayrollResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public virtual async Task<RunPayrollResponse> GetPreviewAsync(
		[FromQuery, Required] string month,
		[FromQuery] Guid? academicYearId = null,
		[FromQuery, Range(0, int.MaxValue)] int page = 0,
		[FromQuery, Range(1, 100)] int pageSize = 50,
		[FromQuery] bool forceRefresh = false)
	{
		return await _runPayrollAppService.GetPreviewAsync(new GetRunPayrollInput
		{
			Month = month,
			AcademicYearId = academicYearId,
			Page = page,
			PageSize = pageSize,
			ForceRefresh = forceRefresh
		});
	}

	[HttpGet("funding-options")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Lock)]
	public Task<List<PayrollFundingOption>> GetFundingOptionsAsync([FromQuery] Guid academicYearId) =>
		_runPayrollAppService.GetFundingOptionsAsync(academicYearId);

	[HttpPost]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Lock)]
	[ProducesResponseType(typeof(PayrollLockResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public virtual async Task<PayrollLockResponse> LockPayrollAsync(
		[FromBody, Required] RunPayrollRequest request)
	{
		return await _runPayrollAppService.LockPayrollAsync(request);
	}

	[HttpGet("locks/{operationId:guid}")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Lock)]
	[ProducesResponseType(typeof(PayrollLockResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<ActionResult<PayrollLockResponse>> GetLockResultAsync(Guid operationId)
	{
		var result = await _runPayrollAppService.GetLockResultAsync(operationId);
		if (result == null) return NotFound();
		return Ok(result);
	}

	[HttpPost("reviews")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Add)]
	[ProducesResponseType(typeof(PayrollLockResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public virtual async Task<PayrollLockResponse> MarkReviewedAsync(
		[FromBody, Required] PayrollRunReviewRequest request)
	{
		return await _runPayrollAppService.MarkReviewedAsync(request);
	}

	[HttpDelete("reviews")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Add)]
	[ProducesResponseType(typeof(PayrollLockResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public virtual async Task<PayrollLockResponse> UnmarkReviewedAsync(
		[FromBody, Required] PayrollRunReviewRequest request)
	{
		return await _runPayrollAppService.UnmarkReviewedAsync(request);
	}

	[HttpGet("adjustments")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View)]
	[ProducesResponseType(typeof(List<PayrollAdjustmentDto>), StatusCodes.Status200OK)]
	public virtual async Task<List<PayrollAdjustmentDto>> GetAdjustmentsAsync(
		[FromQuery, Required] string month,
		[FromQuery] Guid? employeeId = null,
		[FromQuery] Guid? academicYearId = null)
	{
		return await _runPayrollAppService.GetAdjustmentsAsync(month, employeeId, academicYearId);
	}

	[HttpPost("adjustments")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	[ProducesResponseType(typeof(PayrollAdjustmentDto), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public virtual async Task<PayrollAdjustmentDto> CreateAdjustmentAsync(
		[FromBody, Required] PayrollAdjustmentRequest request)
	{
		return await _runPayrollAppService.CreateAdjustmentAsync(request);
	}

	[HttpGet("adjustments/earning-options")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public Task<List<PayrollAdjustmentEarningOption>> GetAdjustmentEarningOptionsAsync() =>
		_runPayrollAppService.GetAdjustmentEarningOptionsAsync();

	[HttpPut("adjustments/{id:guid}")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	[ProducesResponseType(typeof(PayrollAdjustmentDto), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public virtual async Task<PayrollAdjustmentDto> UpdateAdjustmentAsync(
		[FromRoute] Guid id,
		[FromBody, Required] PayrollAdjustmentRequest request)
	{
		return await _runPayrollAppService.UpdateAdjustmentAsync(id, request);
	}

	[HttpDelete("adjustments/{id:guid}")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public virtual async Task<IActionResult> DeleteAdjustmentAsync([FromRoute] Guid id)
	{
		await _runPayrollAppService.DeleteAdjustmentAsync(id);
		return NoContent();
	}

	[HttpGet("tds-availability")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public Task<bool> HasTdsRulesAsync([FromQuery] string month) => _runPayrollAppService.HasTdsRulesAsync(month);

	[HttpPost("tds-preview")]
	[Volo.Abp.Auditing.DisableAuditing]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public Task<SalaryTdsPreview> PreviewTdsAsync([FromBody] SalaryTdsPreviewRequest request) =>
		_runPayrollAppService.PreviewTdsAsync(request);

	[HttpPost("tds-decisions")]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public virtual async Task<IActionResult> RecordNoTdsDueAsync(
		[FromBody, Required] SalaryTdsDecisionRequest request)
	{
		await _runPayrollAppService.RecordNoTdsDueAsync(request);
		return NoContent();
	}
}

