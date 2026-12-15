using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Employees.Dashboard;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Employees;

[Area("app"), RemoteService(Name = "Default"), Authorize, Route("api/staff/self")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public class StaffSelfServiceController(IStaffSelfServiceAppService staff) : AbpControllerBase
{
	[HttpGet("access")]
	public Task<StaffSelfServiceAccess> GetAccessAsync() => staff.GetAccessAsync();

	[HttpGet("attendance")]
	public Task<EmployeeDashboardDto> GetAttendanceAsync([FromQuery] DateTime? date) => staff.GetAttendanceAsync(date);

	[HttpGet("payslips")]
	public Task<PagedResultDto<StaffIssuedPayslip>> GetPayslipsAsync([FromQuery] PagedResultRequestDto input) =>
		staff.GetPayslipsAsync(input);

	[HttpGet("payslips/{monthYear}/pdf")]
	public async Task<IActionResult> GetPayslipPdfAsync(string monthYear) =>
		File(await staff.GetPayslipPdfAsync(monthYear), "application/pdf", $"Payslip_{monthYear}.pdf");
}
