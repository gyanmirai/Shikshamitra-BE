using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Payslips = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Payroll.SalarySlips;

[Area("app"), RemoteService(Name = "Default"), Authorize, Route("api/payroll/payslip-documents")]
public class PayslipDocumentController(IPayslipDocumentAppService documents) : AbpControllerBase
{
	[HttpGet] public Task<List<PayslipDocumentDto>> GetAsync(Guid employeeId, string monthYear) => documents.GetAsync(employeeId, monthYear);
	[HttpGet("issued")]
	public Task<PagedResultDto<IssuedPayslipListItem>> GetIssuedAsync([FromQuery] IssuedPayslipListInput input) =>
		documents.GetIssuedAsync(input);
	[Volo.Abp.Auditing.Audited]
	[HttpGet("{id}/pdf")]
	public async Task<IActionResult> GetPdfAsync(Guid id) => File(await documents.GetPdfAsync(id), "application/pdf", $"Payslip_{id:N}.pdf");
	[HttpPost("payment"), Authorize(Payslips.View), Authorize(Payslips.Add)]
	public Task RecordPaymentAsync(RecordPayslipPaymentDto input) => documents.RecordPaymentAsync(input);
	[HttpPost("replace-facts")] public Task<PayslipDocumentDto> ReplaceFactsAsync(ReplacePayslipFactsDto input) => documents.ReplaceFactsAsync(input);
}
