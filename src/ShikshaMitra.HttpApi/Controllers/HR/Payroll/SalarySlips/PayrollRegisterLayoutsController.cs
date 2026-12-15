using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Payroll.SalarySlips;

[Area("app"), RemoteService(Name = "Default"), Authorize, Route("api/payroll/register-layouts")]
public class PayrollRegisterLayoutsController(IPayrollRegisterLayoutAppService layouts) : AbpControllerBase
{
	[HttpGet] public Task<PayrollRegisterLayoutsDto> GetAsync() => layouts.GetAsync();
	[HttpPut("personal")] public Task<PayrollRegisterSavedLayout> SavePersonalAsync(PayrollRegisterSavedLayout input) =>
		layouts.SavePersonalAsync(input);
	[HttpPut("school")] public Task<PayrollRegisterSavedLayout> SaveSchoolAsync(PayrollRegisterSavedLayout input) =>
		layouts.SaveSchoolAsync(input);
}
