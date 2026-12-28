using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;

namespace ShikshaMitra.Controllers.HR.AttendanceAndLeaves;

public partial class LeaveManagementController
{
	[HttpPost]
	[Consumes("multipart/form-data")]
	[ProducesResponseType(typeof(LeaveRequestCreatedResponse), StatusCodes.Status201Created)]
	public virtual async Task<ActionResult<LeaveRequestCreatedResponse>> CreateAsync(
		[FromQuery, Required] Guid academicYearId,
		[FromForm] string? paidType,
		[FromForm] Guid? forEmployeeId,
		[FromForm] Guid? employeeId,
		[FromForm, Required] DateTimeOffset startDate,
		[FromForm, Required] DateTimeOffset endDate,
		[FromForm] bool halfDay,
		[FromForm] LeaveHalfDaySession? halfDaySession,
		[FromForm] LeaveHalfDayConfirmationDto confirmation,
		[FromForm] List<DateOnly>? confirmedWorkedDates,
		[FromForm, Required, MinLength(5), MaxLength(500)] string reason,
		IFormFile? file,
		[ModelBinder(Name = "attachment.File")] IFormFile? attachmentFile)
	{
		var createDto = new LeaveRequestCreateDto
		{
			PaidType = paidType,
			ForEmployeeId = forEmployeeId ?? employeeId,
			StartDate = startDate.Date,
			EndDate = endDate.Date,
			HalfDay = halfDay,
			HalfDaySession = halfDaySession,
			Reason = reason,
			ShiftHalf = confirmation.ShiftHalf,
			ConfirmedDate = confirmation.ConfirmedDate,
			ConfirmedLeaveStart = confirmation.ConfirmedLeaveStart,
			ConfirmedLeaveEnd = confirmation.ConfirmedLeaveEnd,
			ConfirmedExpectedWorkStart = confirmation.ConfirmedExpectedWorkStart,
			ConfirmedExpectedWorkEnd = confirmation.ConfirmedExpectedWorkEnd,
			ConfirmedSchoolTimeZoneId = confirmation.ConfirmedSchoolTimeZoneId,
			ConfirmedWorkedDates = confirmedWorkedDates
		};
		var uploadedFile = file ?? attachmentFile;
		var created = uploadedFile is null
			? await _leaveManagementAppService.CreateAsync(academicYearId, createDto)
			: await _leaveManagementAppService.CreateAsync(academicYearId, createDto, uploadedFile);
		return StatusCode(StatusCodes.Status201Created, LeaveManagementContractMapper.ToCreatedResponse(created));
	}

	[HttpPost("my")]
	[Consumes("multipart/form-data")]
	[ProducesResponseType(typeof(LeaveRequestCreatedResponse), StatusCodes.Status201Created)]
	public virtual async Task<ActionResult<LeaveRequestCreatedResponse>> CreateMyAsync(
		[FromQuery, Required] Guid academicYearId,
		[FromForm] string? paidType,
		[FromForm, Required] DateTimeOffset startDate,
		[FromForm, Required] DateTimeOffset endDate,
		[FromForm] bool halfDay,
		[FromForm] LeaveHalfDaySession? halfDaySession,
		[FromForm] LeaveHalfDayConfirmationDto confirmation,
		[FromForm] List<DateOnly>? confirmedWorkedDates,
		[FromForm, Required, MinLength(5), MaxLength(500)] string reason,
		IFormFile? file,
		[ModelBinder(Name = "attachment.File")] IFormFile? attachmentFile)
	{
		var createDto = new LeaveRequestCreateDto
		{
			PaidType = paidType,
			StartDate = startDate.Date,
			EndDate = endDate.Date,
			HalfDay = halfDay,
			HalfDaySession = halfDaySession,
			Reason = reason,
			ShiftHalf = confirmation.ShiftHalf,
			ConfirmedDate = confirmation.ConfirmedDate,
			ConfirmedLeaveStart = confirmation.ConfirmedLeaveStart,
			ConfirmedLeaveEnd = confirmation.ConfirmedLeaveEnd,
			ConfirmedExpectedWorkStart = confirmation.ConfirmedExpectedWorkStart,
			ConfirmedExpectedWorkEnd = confirmation.ConfirmedExpectedWorkEnd,
			ConfirmedSchoolTimeZoneId = confirmation.ConfirmedSchoolTimeZoneId,
			ConfirmedWorkedDates = confirmedWorkedDates
		};

		var uploadedFile = file ?? attachmentFile;
		var created = uploadedFile is null
			? await _leaveManagementAppService.CreateMyAsync(academicYearId, createDto)
			: await _leaveManagementAppService.CreateMyAsync(academicYearId, createDto, uploadedFile);
		return StatusCode(StatusCodes.Status201Created, LeaveManagementContractMapper.ToCreatedResponse(created));
	}
}
