using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;

namespace ShikshaMitra.Controllers.HR.AttendanceAndLeaves;

public partial class LeaveManagementController
{
	[HttpGet("{id:guid}/half-day-preview")]
	public Task<LeaveHalfDayPreviewDto> GetApprovalHalfDayPreviewAsync([FromRoute, Required] Guid id) =>
		_leaveManagementAppService.GetApprovalHalfDayPreviewAsync(id);

	[HttpGet("{id:guid}")]
	[ProducesResponseType(typeof(LeaveRequestDetailsResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<LeaveRequestDetailsResponse> GetAsync([FromRoute, Required] Guid id)
	{
		var details = await _leaveManagementAppService.GetAsync(id);
		return LeaveManagementContractMapper.ToDetailsResponse(details);
	}

	[HttpGet("my/{id:guid}")]
	[ProducesResponseType(typeof(LeaveRequestDetailsResponse), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<LeaveRequestDetailsResponse> GetMyAsync([FromRoute, Required] Guid id)
	{
		var details = await _leaveManagementAppService.GetMyAsync(id);
		return LeaveManagementContractMapper.ToDetailsResponse(details);
	}
}
