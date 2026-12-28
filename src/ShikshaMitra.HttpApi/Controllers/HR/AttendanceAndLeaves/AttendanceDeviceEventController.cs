using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Uow;
using Biometric = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_BiometricAttendance;

namespace ShikshaMitra.Controllers.HR.AttendanceAndLeaves;

[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/hr/attendance/device-events")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AttendanceDeviceEventController(IAttendanceDeviceEventAppService service) : AbpControllerBase
{
	[HttpPost]
	[Authorize(Biometric.Add)]
	[UnitOfWork(IsDisabled = true)]
	[RequestSizeLimit(128 * 1024)]
	public Task<List<AttendanceDeviceEventDto>> SubmitAsync([FromBody, Required] AttendanceDeviceSubmissionDto input) =>
		service.SubmitAsync(input);

	[HttpGet]
	[Authorize(Biometric.View)]
	public Task<PagedResultDto<AttendanceDeviceEventDto>> GetListAsync([FromQuery] AttendanceDeviceListDto input) =>
		service.GetListAsync(input);

	[HttpPost("{id:guid}/retry")]
	[Authorize(Biometric.View)]
	[Authorize(Biometric.Add)]
	[UnitOfWork(IsDisabled = true)]
	public Task<AttendanceDeviceEventDto> RetryAsync(Guid id) => service.RetryAsync(id);
}
