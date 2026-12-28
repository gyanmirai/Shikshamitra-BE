using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Payroll.RunPayroll;

[Area("app")]
[Route("api/employees/{employeeId:guid}/final-settlement")]
[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View)]
public class EmployeeFinalSettlementController(IEmployeeFinalSettlementAppService settlements) : AbpControllerBase
{
	[HttpGet]
	public virtual Task<FinalSettlementDto> GetAsync([FromRoute] Guid employeeId) => settlements.GetAsync(employeeId);

	[HttpPut]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public virtual Task<FinalSettlementDto> SaveAsync(
		[FromRoute] Guid employeeId, [FromBody, Required] SaveFinalSettlementRequest input) =>
		settlements.SaveAsync(employeeId, input);

	[HttpDelete]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public virtual Task<FinalSettlementDto> WithdrawAsync(
		[FromRoute] Guid employeeId, [FromQuery, BindRequired] string concurrencyStamp) =>
		settlements.WithdrawAsync(employeeId, concurrencyStamp);
}
