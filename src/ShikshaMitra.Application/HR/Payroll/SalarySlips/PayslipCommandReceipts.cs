using System;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public class PayslipCommandReceipts(
	IRepository<PayrollCommandReceipt, Guid> receipts,
	IRepository<PayslipDocument, Guid> documents,
	IRepository<PayslipCorrection, Guid> corrections,
	ICurrentTenant tenant,
	ICurrentUser actor,
	IGuidGenerator ids) : ITransientDependency
{
	internal const string Start = "PAYSLIP_CORRECTION_START";
	internal const string Replace = "PAYSLIP_FACTS_REPLACE";
	internal const string Apply = "PAYSLIP_CORRECTION_APPLY";
	internal const string Settle = "PAYSLIP_CORRECTION_SETTLE";

	internal async Task<T?> ReplayAsync<T>(string command, Guid key, PayslipDocument source, string fingerprint,
		PayslipCorrection? correction = null, Guid? settlementPreviewId = null) where T : class
	{
		var tenantId = tenant.GetId();
		var actorId = actor.GetId();
		var row = await receipts.FindAsync(receipt => receipt.TenantId == tenantId && receipt.ActorId == actorId &&
			receipt.Command == command && receipt.Key == key);
		if (row is null) return null;
		if (row.Fingerprint != fingerprint) throw new BusinessException("PAYROLL_COMMAND_KEY_CONFLICT");
		if (row.BindingVersion != PayrollCommandReceipt.ScopedBindingVersion || string.IsNullOrWhiteSpace(row.BindingJson))
			throw PayrollLockReceipts.Invalid();
		var binding = Read<Binding>(row.BindingJson);
		if (binding.Command != command || binding.CommandFingerprint != row.Fingerprint ||
			binding.ResultId != row.ResultId || binding.ResultDigest != PayrollSubmissionEvidence.Fingerprint(row.ResultJson) ||
			binding.EmployeeId != source.EmployeeId || binding.SlipId != source.SalarySlipId || binding.Month != source.MonthYear ||
			source.TenantId != tenantId || binding.SourceDocument != PayrollReceiptDocument.From(source) ||
			binding.SettlementPreviewId != settlementPreviewId || command == Settle && settlementPreviewId is null)
			throw PayrollLockReceipts.Invalid();
		if (command == Start)
		{
			var draft = await corrections.FindAsync(binding.ResultId);
			if (draft is null || draft.TenantId != tenantId || draft.EmployeeId != source.EmployeeId ||
				draft.SalarySlipId != source.SalarySlipId || draft.SourceDocumentId != source.Id ||
				draft.CorrectionBasisVersion != source.CorrectionBasisVersion || draft.RootSourceDocumentId != binding.SourceDocument.RootDocumentId)
				throw PayrollLockReceipts.Invalid();
		}
		if (command is Apply or Settle && (correction is null || correction.Id != row.ResultId ||
			correction.Status != "APPLIED" || correction.ResultDocumentId != binding.ResultDocument?.Id ||
			correction.SettlementMonth != binding.SettlementMonth || binding.CandidateDigest != CandidateDigest(correction)))
			throw PayrollLockReceipts.Invalid();
		if (binding.ResultDocument is { } document)
		{
			var issued = await documents.FindAsync(document.Id);
			if (issued is null || issued.TenantId != tenantId || issued.EmployeeId != source.EmployeeId ||
				issued.SalarySlipId != source.SalarySlipId || issued.MonthYear != source.MonthYear ||
				issued.ReplacesDocumentId != source.Id || PayrollReceiptDocument.From(issued) != document)
				throw PayrollLockReceipts.Invalid();
		}
		else if (command is Replace or Apply) throw PayrollLockReceipts.Invalid();
		return Read<T>(row.ResultJson);
	}

	internal Task RecordAsync<T>(string command, Guid key, PayslipDocument source, string fingerprint, Guid resultId,
		T result, PayslipDocument? resultDocument = null, PayslipCorrection? correction = null, Guid? settlementPreviewId = null)
	{
		var response = JsonSerializer.Serialize(result);
		var binding = new Binding(command, fingerprint, source.MonthYear, source.SalarySlipId, source.EmployeeId,
			PayrollReceiptDocument.From(source), resultId, PayrollSubmissionEvidence.Fingerprint(response),
			resultDocument is null ? null : PayrollReceiptDocument.From(resultDocument),
			correction?.SettlementMonth, correction?.CorrectionBasisVersion is null ? null : CandidateDigest(correction), settlementPreviewId);
		return receipts.InsertAsync(new PayrollCommandReceipt(ids.Create(), tenant.GetId(), actor.GetId(), command, key,
			fingerprint, resultId, response, PayrollCommandReceipt.ScopedBindingVersion, JsonSerializer.Serialize(binding)));
	}

	private static string CandidateDigest(PayslipCorrection correction)
	{
		var basis = FrozenPayrollAttendanceBasis.Read(correction.CorrectionBasisVersion, correction.OriginalAttendanceEvidenceJson)
			?? throw PayrollLockReceipts.Invalid();
		return PayrollSubmissionEvidence.Fingerprint(FrozenPayslipAttendanceReplay.Read(basis, correction.AttendanceJson));
	}

	private static T Read<T>(string value) where T : class
	{
		try { return JsonSerializer.Deserialize<T>(value) ?? throw PayrollLockReceipts.Invalid(); }
		catch (JsonException) { throw PayrollLockReceipts.Invalid(); }
	}

	private sealed record Binding(string Command, string CommandFingerprint, string Month, Guid SlipId, Guid EmployeeId,
		PayrollReceiptDocument SourceDocument, Guid ResultId, string ResultDigest, PayrollReceiptDocument? ResultDocument,
		string? SettlementMonth, string? CandidateDigest, Guid? SettlementPreviewId);
}
