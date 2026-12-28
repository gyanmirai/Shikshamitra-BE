using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Payroll.SalaryPayments;

[Area("app"), RemoteService(Name = "Default"), Authorize, Route("api/payroll/salary-payments")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class SalaryPaymentController(ISalaryPaymentAppService payments) : AbpControllerBase
{
	private const string ExcelType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

	[HttpGet]
	public Task<SalaryPaymentMonthDto> GetMonthAsync(string monthYear) => payments.GetMonthAsync(monthYear);

	[HttpPost("bank-sheet")]
	public async Task<IActionResult> CreateBankSheetAsync([FromBody] CreateSalaryBankSheetDto input) =>
		File(await payments.CreateBankSheetAsync(input), ExcelType, $"Salary_bank_sheet_{input.MonthYear}.xlsx");

	[HttpPost("record")]
	public Task<RecordSalaryPaymentsResultDto> RecordAsync([FromBody] RecordSalaryPaymentsDto input) => payments.RecordAsync(input);
}
