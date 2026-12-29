using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using Reconciliation = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance.Accounts_Reconciliation;
using Payslips = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Payroll.SalaryPayments;

[Area("app"), RemoteService(Name = "Default"), Authorize, Route("api/payroll/salary-payments")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class SalaryPaymentController(ISalaryPaymentAppService payments) : AbpControllerBase
{
	private const string ExcelType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

	[HttpGet, Authorize(Payslips.View)]
	public Task<SalaryPaymentMonthDto> GetMonthAsync(string monthYear, [FromQuery] SalaryPaymentQueryDto input) =>
		payments.GetMonthAsync(monthYear, input);

	[HttpPost("selection"), Authorize(Payslips.View)]
	public Task<SalaryPaymentSelectionDto> GetSelectionAsync([FromBody] SalaryPaymentSelectionInput input) =>
		payments.GetSelectionAsync(input);

	[HttpPost("bank-sheet")]
	public async Task<IActionResult> CreateBankSheetAsync([FromBody] CreateSalaryBankSheetDto input) =>
		File(await payments.CreateBankSheetAsync(input), ExcelType, $"Salary_bank_sheet_{input.MonthYear}.xlsx");

	[HttpPost("record"), Authorize(Payslips.View), Authorize(Payslips.Add)]
	public Task<RecordSalaryPaymentsResultDto> RecordAsync([FromBody] RecordSalaryPaymentsDto input) => payments.RecordAsync(input);

	[HttpPost("exceptions"), Authorize(Payslips.View), Authorize(Payslips.Add)]
	public Task<SalaryPaymentExceptionDto> OpenExceptionAsync([FromBody] OpenSalaryPaymentExceptionDto input) =>
		payments.OpenExceptionAsync(input);

	[HttpPost("exceptions/{id}/resolve"), Authorize(Payslips.View), Authorize(Reconciliation.View), Authorize(Reconciliation.Add)]
	public Task<SalaryPaymentExceptionDto> ResolveExceptionAsync(Guid id, [FromBody] ResolveSalaryPaymentExceptionDto input) =>
		payments.ResolveExceptionAsync(id, input);
}
