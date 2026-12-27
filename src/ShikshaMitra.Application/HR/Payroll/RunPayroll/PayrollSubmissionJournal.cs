using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Persist command results and audit events, then verify current scope before replay.</summary>
public class PayrollSubmissionJournal(
	PayrollApprovalAccess access,
	PayrollSubmissionReader reader,
	IRepository<PayrollCommandReceipt, Guid> receipts,
	PayrollLockReceipts receiptDocuments,
	IGuidGenerator guids,
	HrAuditWriter audit) : ITransientDependency
{
	private const string SectionCommand = "submit-sections";

	internal async Task<List<PayrollSubmissionDto>?> ReplaySectionsAsync(Guid key, string fingerprint)
	{
		var receipt = await receipts.FindAsync(x => x.TenantId == access.TenantId && x.ActorId == access.ActorId && x.Command == SectionCommand && x.Key == key);
		if (receipt != null)
		{
			if (receipt.Fingerprint != fingerprint) throw new BusinessException("PAYROLL_COMMAND_KEY_CONFLICT");
			var recorded = JsonSerializer.Deserialize<List<PayrollSubmissionDto>>(receipt.ResultJson)!;
			var currentSettings = await access.ReadSettingsAsync();
			foreach (var result in recorded)
			{
				var batch = await reader.GetBatchAsync(result.Id);
				if (!(await reader.ReadRolesAsync(batch, currentSettings, await reader.ReadRowsAsync(batch))).Submitter)
					throw new AbpAuthorizationException();
			}
			return recorded;
		}
		return null;
	}

	internal async Task RecordSectionsAsync(Guid key, string fingerprint, List<PayrollSubmissionDto> results)
	{
		await receipts.InsertAsync(new PayrollCommandReceipt(guids.Create(), access.TenantId, access.ActorId,
			SectionCommand, key, fingerprint, results[0].Id, JsonSerializer.Serialize(results)));
	}

	internal async Task WriteAuditAsync(PayrollSubmission batch, PayrollApprovalSettings? setting, string command, string? reason) =>
		await audit.WriteAsync(batch.AcademicYearId, "payroll_submission", batch.Id, batch.Month, command,
			$"Payroll batch {batch.State.ToLowerInvariant()}.", reason,
			context: new { batch.Version, batch.StaffCount, batch.ApproverId, batch.StageId, batch.ReviewerRoleId,
				SettingsVersion = setting?.Version, batch.ReasonCode, batch.CycleId, batch.ReturnedEmployeeIds });

	internal async Task<PayrollSubmissionDto?> ReplayAsync(string command, Guid key, string fingerprint)
	{
		var receipt = await receipts.FindAsync(x => x.TenantId == access.TenantId && x.ActorId == access.ActorId && x.Command == command && x.Key == key);
		if (receipt == null) return null;
		if (receipt.Fingerprint != fingerprint) throw new BusinessException("PAYROLL_COMMAND_KEY_CONFLICT");
		var batch = await reader.GetBatchAsync(receipt.ResultId);
		var rows = await reader.ReadRowsAsync(batch);
		var roles = await reader.ReadRolesAsync(batch, await access.ReadSettingsAsync(), rows);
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
		await receiptDocuments.VerifyDocumentsAsync(batch.Month, binding.Documents);
		return result;
	}

	internal async Task<PayrollSubmissionDto> RecordAsync(PayrollSubmission batch, PayrollApprovalSettings? setting, PayrollSubmissionRoles roles,
		string command, Guid key, string fingerprint, string? reason, bool stale,
		IReadOnlyList<Guid>? scopedEmployees = null, IReadOnlyList<PayrollReceiptOutcome>? issued = null)
	{
		var dto = await reader.DescribeAsync(batch, roles, setting, stale);
		var json = JsonSerializer.Serialize(dto);
		var binding = command == "finalize" ? new FinalizeBinding(command, batch.Id, batch.SourceRunId, batch.Month,
			fingerprint, PayrollSubmissionEvidence.Fingerprint(json), scopedEmployees!.OrderBy(id => id).ToArray(),
			issued!.OrderBy(row => row.EmployeeId).ToArray()) : null;
		await receipts.InsertAsync(new PayrollCommandReceipt(guids.Create(), access.TenantId, access.ActorId,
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
