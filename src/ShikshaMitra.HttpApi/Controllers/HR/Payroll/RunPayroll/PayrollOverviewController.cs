using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Payroll.RunPayroll;

/// <summary>Any one of three payroll views opens the overview. The service decides which sections each may read.</summary>
[Area("app")]
[RemoteService(Name = "Default")]
[Route("api/payroll/run/overview")]
[Authorize]
public class PayrollOverviewController(IPayrollOverviewAppService overview) : AbpControllerBase
{
	[HttpGet]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public virtual Task<PayrollOverviewDto> GetAsync([FromQuery] PayrollPreviewMonthInput input) => overview.GetAsync(input);
}
