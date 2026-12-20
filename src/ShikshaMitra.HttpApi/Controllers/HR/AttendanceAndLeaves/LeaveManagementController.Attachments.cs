using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;

namespace ShikshaMitra.Controllers.HR.AttendanceAndLeaves;

public partial class LeaveManagementController
{
	[HttpGet("{id:guid}/attachment")]
	[ProducesResponseType(typeof(LeaveAttachmentDto), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<LeaveAttachmentDto> GetAttachmentAsync([FromRoute, Required] Guid id)
	{
		return await _leaveManagementAppService.GetAttachmentAsync(id);
	}

	[HttpGet("my/{id:guid}/attachment")]
	[ProducesResponseType(typeof(LeaveAttachmentDto), StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<LeaveAttachmentDto> GetMyAttachmentAsync([FromRoute, Required] Guid id)
	{
		return await _leaveManagementAppService.GetMyAttachmentAsync(id);
	}

	[HttpGet("{id:guid}/attachment/download")]
	[ProducesResponseType(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<IActionResult> DownloadAttachmentAsync([FromRoute, Required] Guid id)
	{
		var attachment = await _leaveManagementAppService.GetAttachmentAsync(id);
		return File(attachment.FileContent, attachment.ContentType, attachment.FileName);
	}

	[HttpGet("my/{id:guid}/attachment/download")]
	[ProducesResponseType(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public virtual async Task<IActionResult> DownloadMyAttachmentAsync([FromRoute, Required] Guid id)
	{
		var attachment = await _leaveManagementAppService.GetMyAttachmentAsync(id);
		return File(attachment.FileContent, attachment.ContentType, attachment.FileName);
	}
}
