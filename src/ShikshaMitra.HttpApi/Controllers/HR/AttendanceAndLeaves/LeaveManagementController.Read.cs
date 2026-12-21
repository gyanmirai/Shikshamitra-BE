using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.Controllers.HR.AttendanceAndLeaves;

public partial class LeaveManagementController
{
	[HttpGet("my/effective-policy")]
	public Task<EffectiveLeavePolicyDto?> GetMyEffectiveLeavePolicyAsync(
		[FromQuery, Required] Guid academicYearId, [FromQuery, Required] DateTime date) =>
		_leaveManagementAppService.GetMyEffectiveLeavePolicyAsync(academicYearId, date);

	[HttpGet("half-day-capability")]
	public Task<LeaveHalfDayCapabilityDto> GetHalfDayCapabilityAsync([FromQuery, Required] Guid employeeId) =>
		_leaveManagementAppService.GetHalfDayCapabilityAsync(employeeId, selfService: false);

	[HttpGet("my/half-day-capability")]
	public Task<LeaveHalfDayCapabilityDto> GetMyHalfDayCapabilityAsync() =>
		_leaveManagementAppService.GetHalfDayCapabilityAsync(employeeId: null, selfService: true);

	[HttpGet("half-day-preview")]
	public Task<LeaveHalfDayPreviewDto> GetHalfDayPreviewAsync(
		[FromQuery, Required] Guid academicYearId, [FromQuery, Required] DateOnly date,
		[FromQuery, Required] string shiftHalf, [FromQuery, Required] Guid employeeId) =>
		_leaveManagementAppService.GetHalfDayPreviewAsync(academicYearId, date, shiftHalf, employeeId, selfService: false);

	[HttpGet("my/half-day-preview")]
	public Task<LeaveHalfDayPreviewDto> GetMyHalfDayPreviewAsync(
		[FromQuery, Required] Guid academicYearId, [FromQuery, Required] DateOnly date, [FromQuery, Required] string shiftHalf) =>
		_leaveManagementAppService.GetHalfDayPreviewAsync(academicYearId, date, shiftHalf, employeeId: null, selfService: true);

	[HttpGet]
	[ProducesResponseType(typeof(LeaveManagementListResponse), StatusCodes.Status200OK)]
	public virtual async Task<LeaveManagementListResponse> GetListAsync(
		[FromQuery, Required] Guid academicYearId,
		[FromQuery(Name = "month-year")] DateTime? monthYear,
		[FromQuery] string? search = null,
		[FromQuery, Range(1, int.MaxValue)] int page = 1,
		[FromQuery, Range(1, 500)] int pageSize = 10,
		[FromQuery] string? status = null,
		[FromQuery] Guid? leavePolicyId = null,
		[FromQuery] string? paidType = null,
		[FromQuery] Guid? employeeId = null)
	{
		var input = new LeaveManagementGetListInput
		{
			AcademicYearId = academicYearId,
			MonthYearAnchor = monthYear,
			Search = search,
			Page = page,
			PageSize = pageSize,
			Status = ParseStatus(status),
			EmployeeId = employeeId,
			LeavePolicyId = leavePolicyId,
			PaidType = paidType
		};
		var result = await _leaveManagementAppService.GetListAsync(input);
		return LeaveManagementContractMapper.ToListResponse(result, page, pageSize);
	}

	[HttpGet("my")]
	[ProducesResponseType(typeof(LeaveManagementListResponse), StatusCodes.Status200OK)]
	public virtual async Task<LeaveManagementListResponse> GetMyListAsync(
		[FromQuery, Required] Guid academicYearId,
		[FromQuery(Name = "month-year")] DateTime? monthYear,
		[FromQuery] string? search = null,
		[FromQuery, Range(1, int.MaxValue)] int page = 1,
		[FromQuery, Range(1, 500)] int pageSize = 10,
		[FromQuery] string? status = null,
		[FromQuery] Guid? leavePolicyId = null,
		[FromQuery] string? paidType = null)
	{
		var input = new LeaveManagementGetListInput
		{
			AcademicYearId = academicYearId,
			MonthYearAnchor = monthYear,
			Search = search,
			Page = page,
			PageSize = pageSize,
			Status = ParseStatus(status),
			LeavePolicyId = leavePolicyId,
			PaidType = paidType
		};
		var result = await _leaveManagementAppService.GetMyListAsync(input);
		return LeaveManagementContractMapper.ToListResponse(result, page, pageSize);
	}

	[HttpGet("balances")]
	[ProducesResponseType(typeof(LeaveBalanceListDto), StatusCodes.Status200OK)]
	public virtual async Task<LeaveBalanceListDto> GetBalancesAsync(
		[FromQuery, Required] Guid academicYearId,
		[FromQuery] Guid? employeeId = null)
	{
		return await _leaveManagementAppService.GetBalancesAsync(academicYearId, employeeId);
	}

	[HttpGet("my/balances")]
	[ProducesResponseType(typeof(LeaveBalanceListDto), StatusCodes.Status200OK)]
	public virtual async Task<LeaveBalanceListDto> GetMyBalancesAsync(
		[FromQuery, Required] Guid academicYearId)
	{
		return await _leaveManagementAppService.GetMyBalancesAsync(academicYearId);
	}

	[HttpGet("calendar")]
	[ProducesResponseType(typeof(LeaveManagementCalendarResultDto), StatusCodes.Status200OK)]
	public virtual async Task<LeaveManagementCalendarResultDto> GetCalendarAsync(
		[FromQuery, Required] Guid academicYearId,
		[FromQuery, Required] DateTimeOffset rangeStart,
		[FromQuery, Required] DateTimeOffset rangeEnd,
		[FromQuery] string? search = null,
		[FromQuery, Range(1, int.MaxValue)] int page = 1,
		[FromQuery, Range(1, 500)] int pageSize = 100,
		[FromQuery] string? status = null,
		[FromQuery] Guid? leavePolicyId = null,
		[FromQuery] string? paidType = null)
	{
		var input = new LeaveManagementCalendarInput
		{
			AcademicYearId = academicYearId,
			RangeStart = rangeStart,
			RangeEnd = rangeEnd,
			Search = search,
			Page = page,
			PageSize = pageSize,
			Status = ParseStatus(status),
			LeavePolicyId = leavePolicyId,
			PaidType = paidType
		};
		return await _leaveManagementAppService.GetCalendarAsync(input);
	}

	[HttpGet("export")]
	public virtual async Task<FileContentResult> ExportAsync(
		[FromQuery, Required] Guid academicYearId,
		[FromQuery(Name = "month-year")] DateTime? monthYear,
		[FromQuery] string? search = null,
		[FromQuery] string? status = null,
		[FromQuery] Guid? leavePolicyId = null,
		[FromQuery] string? paidType = null)
	{
		var input = new LeaveManagementGetListInput
		{
			AcademicYearId = academicYearId,
			MonthYearAnchor = monthYear,
			Search = search,
			Page = 1,
			PageSize = 1000,
			Status = ParseStatus(status),
			LeavePolicyId = leavePolicyId,
			PaidType = paidType
		};
		var bytes = await _leaveManagementAppService.ExportToExcelAsync(input);
		return new FileContentResult(bytes, ExcelContentType) { FileDownloadName = "leave-requests.xlsx" };
	}
}
