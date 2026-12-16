using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollLockReceipts(
	PayrollApprovalAccess approvalAccess,
	IRepository<PayrollCommandReceipt, Guid> receipts,
	IPayrollInputRevisionStore revisions,
	PayrollPreviewRunAppService previews,
	IGuidGenerator guidGenerator) : ITransientDependency
{
	private const string LockCommand = "DIRECT_LOCK";

	// Called inside the lock transaction. The tenant fence also serializes key reuse across months.
	internal async Task<(string Fingerprint, PayrollLockResponse? Saved)> PrepareAsync(
		Guid operationId,
		RunPayrollRequest request,
		string internalMonthYear,
		Guid? academicYearId)
	{
		await revisions.LockAsync();
		var fingerprint = PayrollSubmissionEvidence.Fingerprint(new
		{
			Month = internalMonthYear,
			AcademicYearId = academicYearId,
			request.PreviewRunId,
			EmployeeIds = request.EmployeeIds?.Distinct().OrderBy(id => id).ToArray(),
			Reason = request.SectionReviewOverrideReason?.Trim()
		});
		var receipt = await FindReceiptAsync(operationId);
		if (receipt == null) return (fingerprint, null);
		if (receipt.Fingerprint != fingerprint) throw new BusinessException("PAYROLL_COMMAND_KEY_CONFLICT");

		return (fingerprint, await ReadReceiptAsync(receipt));
	}

	internal Task SaveAsync(Guid operationId, string fingerprint, Guid previewRunId, PayrollLockResponse response) =>
		receipts.InsertAsync(new PayrollCommandReceipt(guidGenerator.Create(), approvalAccess.TenantId,
			approvalAccess.ActorId, LockCommand, operationId, fingerprint, previewRunId, JsonSerializer.Serialize(response)));

	internal async Task<PayrollLockResponse?> GetResultAsync(Guid operationId) =>
		await FindReceiptAsync(operationId) is { } receipt ? await ReadReceiptAsync(receipt) : null;

	private Task<PayrollCommandReceipt?> FindReceiptAsync(Guid operationId) =>
		receipts.FindAsync(x => x.TenantId == approvalAccess.TenantId && x.ActorId == approvalAccess.ActorId
			&& x.Command == LockCommand && x.Key == operationId);

	private async Task<PayrollLockResponse> ReadReceiptAsync(PayrollCommandReceipt receipt)
	{
		await previews.GetAuthorizedRunAsync(receipt.ResultId);
		// An unreadable stored result must never be interpreted as permission to issue again.
		return JsonSerializer.Deserialize<PayrollLockResponse>(receipt.ResultJson)
			?? throw new JsonException("Missing payroll lock receipt result.");
	}
}
