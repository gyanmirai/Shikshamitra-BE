using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public partial class PayslipIssuanceService
{
	public async Task<PayslipDocument> ReplaceFactsAsync(SalarySlip slip, PayslipDocument previous, Guid requestId, string reason)
	{
		var historical = await FindHistoricalReplacementAsync(previous, requestId, reason);
		return await ReplaceFactsAsync(slip, previous, requestId, reason, historical, ensureNoPendingCorrectionAsync: null);
	}

	internal async Task<PayslipDocument?> FindHistoricalReplacementAsync(PayslipDocument previous, Guid requestId, string? reason)
	{
		var repeated = await documents.FindAsync(x => x.SalarySlipId == previous.SalarySlipId && x.RequestId == requestId);
		if (repeated is not null && (repeated.ReplacesDocumentId != previous.Id || repeated.ReplacementReason != reason?.Trim() ||
			previous.CorrectionBasisVersion.HasValue || previous.CorrectionBasisJson is not null || repeated.CorrectionBasisVersion.HasValue ||
			repeated.GetProperty<bool>(PayslipCommandReceipts.RequiredReceiptProperty)))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		return repeated;
	}

	internal async Task<PayslipDocument> ReplaceFactsAsync(SalarySlip slip, PayslipDocument previous, Guid requestId, string reason,
		PayslipDocument? historical, Func<Task>? ensureNoPendingCorrectionAsync)
	{
		if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000 || requestId == Guid.Empty ||
			slip.Status is not (SalarySlipStatus.Finalized or SalarySlipStatus.Paid))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		slip.EnsureNoPaymentException();
		ValidateDocumentBasis(previous);
		if (ensureNoPendingCorrectionAsync is not null) await ensureNoPendingCorrectionAsync();
		if (historical is not null) return historical;
		if ((await GetCurrentAsync(slip.Id)).Id != previous.Id) throw new BusinessException(HRErrorCodes.PayslipConflict);
		await deliveryQueue.EnsureDocumentCanChangeAsync(previous.Id);
		var employee = employeeBatch?.GetValueOrDefault(slip.EmployeeId) ?? await employees.GetAsync(slip.EmployeeId, includeDetails: false);
		var details = bankBatch == null ? await payrollDetails.GetByEmployeeIdAsync(slip.EmployeeId) : bankBatch.GetValueOrDefault(slip.EmployeeId);
		var school = await EnsureSchoolConfiguredAsync();
		var dto = ReadFacts(previous, SalarySlipStatus.Finalized);
		dto.NetPayInWords = IndianCurrencyWords.Format(dto.NetSalary);
		dto.EmployeeName = employee.EmployeeName;
		dto.EmployeeCode = employee.EmployeeCode;
		dto.Department = employee.Department;
		dto.Designation = employee.Designation;
		dto.DateOfJoining = employee.DateOfJoining;
		dto.BankName = details?.BankName;
		dto.MaskedAccountNumber = SalarySlipProjectionFormatting.MaskAccountNumber(details?.AccountNumber);
		dto.IfscCode = details?.IfscCode;
		// Statutory identities remain calculated payroll evidence, rather than today's enrollment.
		dto.DocumentId = GuidGenerator.Create();
		dto.DocumentRevision = previous.Revision + 1;
		dto.ProcessedDate = Clock.Now;
		dto.SlipNumber = $"PS-{slip.Id:N}-R{dto.DocumentRevision}";
		var model = await PrepareModelAsync(dto, school);
		var document = new PayslipDocument(dto.DocumentId.Value, slip.TenantId, slip.Id, slip.EmployeeId, slip.MonthYear,
			dto.DocumentRevision.Value, dto.ProcessedDate, CurrentUser.Id, JsonSerializer.Serialize(dto), pdfService.Generate(model),
			previous.Id, reason, requestId, previous.CorrectionBasisVersion, previous.CorrectionBasisJson);
		document.SetProperty(PayslipCommandReceipts.RequiredReceiptProperty, true);
		SalaryBankReview.Capture(document, details, paymentProtection);
		await documents.InsertAsync(document);
		if (school.AutomaticEmail) await deliveryQueue.QueueAsync(document, document.Id, automatic: true);
		return document;
	}

	internal static FrozenPayrollAttendanceBasis? ValidateDocumentBasis(PayslipDocument document)
		=> ValidateDocumentBasis(PayslipDocumentBasisEvidence.FromDocument(document));

	internal static FrozenPayrollAttendanceBasis? ValidateDocumentBasis(PayslipDocumentBasisEvidence document)
	{
		var basis = FrozenPayrollAttendanceBasis.Read(document.CorrectionBasisVersion, document.CorrectionBasisJson);
		if (basis is not null && (basis.EmployeeId != document.EmployeeId || basis.TenantId != document.TenantId ||
			basis.Month != document.MonthYear || basis.RootSourceDocumentId is null ||
			(document.Revision == 1) != (basis.RootSourceDocumentId == document.Id)))
			throw new BusinessException(HRErrorCodes.PayslipDocumentInvalid);
		return basis;
	}
}

internal sealed record PayslipDocumentBasisEvidence(Guid Id, Guid? TenantId, Guid SalarySlipId,
	Guid EmployeeId, string MonthYear, int Revision, int? CorrectionBasisVersion, string? CorrectionBasisJson)
{
	internal static PayslipDocumentBasisEvidence FromDocument(PayslipDocument document) => new(document.Id,
		document.TenantId, document.SalarySlipId, document.EmployeeId, document.MonthYear, document.Revision,
		document.CorrectionBasisVersion, document.CorrectionBasisJson);
}
