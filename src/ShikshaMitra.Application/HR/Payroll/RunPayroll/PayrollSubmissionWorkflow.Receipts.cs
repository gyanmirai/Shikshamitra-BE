using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSubmissionWorkflow
{
	private async Task<PayrollSubmissionDto?> ReplayAsync(string command, Guid key, string fingerprint)
	{
		var receipt = await receipts.Value.FindAsync(x => x.TenantId == access.TenantId && x.ActorId == access.ActorId && x.Command == command && x.Key == key);
		if (receipt == null) return null;
		if (receipt.Fingerprint != fingerprint) throw new BusinessException("PAYROLL_COMMAND_KEY_CONFLICT");
		var batch = await GetBatchAsync(receipt.ResultId);
		var rows = await ReadRowsAsync(batch);
		var roles = await ReadRolesAsync(batch, await access.ReadSettingsAsync(), rows);
		if (!roles.CanRead) throw new AbpAuthorizationException();
		if (command != "finalize")
		{
			var saved = JsonSerializer.Deserialize<PayrollSubmissionDto>(receipt.ResultJson)!;
			return batch.StageId.HasValue && !await access.CanAsync(access.ActorId, Permission.View)
				? saved with { NetPay = 0m, SalaryVisible = false } : saved;
		}
		if (!roles.Approver) throw new AbpAuthorizationException();
		var result = ReadFinalizeEvidence<PayrollSubmissionDto>(receipt.ResultJson);
		var employeeIds = rows.Select(row => row.EmployeeId).OrderBy(id => id).ToArray();
		if (employeeIds.Length == 0 || employeeIds.Contains(Guid.Empty) || employeeIds.Distinct().Count() != employeeIds.Length ||
			result.Id != batch.Id || result.Month != batch.Month || result.StaffCount != employeeIds.Length ||
			result.State is not (PayrollSubmission.Finalized or PayrollSubmission.Returned))
			throw PayrollLockReceipts.Invalid();
		if (receipt.BindingVersion == PayrollCommandReceipt.LegacyBindingVersion && receipt.BindingJson is null)
			return result;
		if (receipt.BindingVersion != PayrollCommandReceipt.ScopedBindingVersion || string.IsNullOrWhiteSpace(receipt.BindingJson))
			throw PayrollLockReceipts.Invalid();
		var binding = ReadFinalizeEvidence<FinalizeBinding>(receipt.BindingJson);
		if (binding.Command != command || binding.SubmissionId != batch.Id || binding.SourceRunId != batch.SourceRunId || binding.Month != batch.Month ||
			binding.CommandFingerprint != receipt.Fingerprint || binding.ResultDigest != PayrollSubmissionEvidence.Fingerprint(receipt.ResultJson) ||
			binding.EmployeeIds is null || !binding.EmployeeIds.SequenceEqual(employeeIds) ||
			binding.Documents is null || binding.Documents.Any(row => row is null || row.Kind != PayrollReceiptOutcomeKind.Issued || row.Document is null) ||
			(result.State == PayrollSubmission.Finalized
				? !binding.Documents.Select(row => row.EmployeeId).OrderBy(id => id).SequenceEqual(employeeIds)
				: result.State != PayrollSubmission.Returned || binding.Documents.Length != 0))
			throw PayrollLockReceipts.Invalid();
		await ReceiptDocuments.VerifyDocumentsAsync(batch.Month, binding.Documents);
		return result;
	}

	private async Task<PayrollSubmissionDto> RecordAsync(PayrollSubmission batch, PayrollApprovalSettings? setting, SubmissionRoles roles,
		string command, Guid key, string fingerprint, string? reason, bool stale,
		IReadOnlyList<Guid>? scopedEmployees = null, IReadOnlyList<PayrollReceiptOutcome>? issued = null)
	{
		var dto = await DescribeAsync(batch, roles, setting, stale);
		var json = JsonSerializer.Serialize(dto);
		var binding = command == "finalize" ? new FinalizeBinding(command, batch.Id, batch.SourceRunId, batch.Month,
			fingerprint, PayrollSubmissionEvidence.Fingerprint(json), scopedEmployees!.OrderBy(id => id).ToArray(),
			issued!.OrderBy(row => row.EmployeeId).ToArray()) : null;
		await receipts.Value.InsertAsync(new PayrollCommandReceipt(GuidGenerator.Create(), access.TenantId, access.ActorId,
			command, key, fingerprint, batch.Id, json,
			binding is null ? PayrollCommandReceipt.LegacyBindingVersion : PayrollCommandReceipt.ScopedBindingVersion,
			binding is null ? null : JsonSerializer.Serialize(binding)));
		await WriteAuditAsync(batch, setting, command, reason);
		return dto;
	}

	private sealed record FinalizeBinding(string Command, Guid SubmissionId, Guid SourceRunId, string Month,
		string CommandFingerprint, string ResultDigest, Guid[] EmployeeIds, PayrollReceiptOutcome[] Documents);

	private static T ReadFinalizeEvidence<T>(string json) where T : class
	{
		try { return JsonSerializer.Deserialize<T>(json) ?? throw PayrollLockReceipts.Invalid(); }
		catch (JsonException) { throw PayrollLockReceipts.Invalid(); }
	}
}
