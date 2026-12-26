using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollLockReceipts(
	PayrollApprovalAccess approvalAccess,
	IRepository<PayrollCommandReceipt, Guid> receipts,
	IPayrollInputRevisionStore revisions,
	PayrollScopedEmployeeResolver scopedEmployees,
	IRepository<PayslipDocument, Guid> documents,
	IAsyncQueryableExecuter queries,
	IGuidGenerator guidGenerator) : ITransientDependency
{
	private const string LockCommand = "DIRECT_LOCK";

	internal async Task<PayrollLockResponse?> TryReplayAsync(
		Guid operationId,
		RunPayrollRequest request,
		string internalMonthYear)
	{
		await revisions.LockAsync();
		var receipt = await FindReceiptAsync(operationId);
		if (receipt is null)
			return null;

		if (receipt.BindingVersion == PayrollCommandReceipt.LegacyBindingVersion)
		{
			EnsureFingerprint(receipt, request, internalMonthYear, request.AcademicYearId);
			var response = ReadResponse(receipt);
			var requested = request.EmployeeIds?.Distinct().ToArray() ?? [];
			if (requested.Length == 0 || requested.Length != response.EmployeesProcessed + response.EmployeesSkipped + response.EmployeesFailed)
				throw Invalid();
			await EnsureEmployeeScopeAsync(requested);
			return response;
		}

		var binding = ReadBinding(receipt);
		if (request.AcademicYearId != binding.AcademicYearId)
			throw new BusinessException("PAYROLL_COMMAND_KEY_CONFLICT");
		EnsureFingerprint(receipt, request, internalMonthYear, binding.AcademicYearId);
		if (!string.Equals(binding.Month, internalMonthYear, StringComparison.Ordinal))
			throw Invalid();
		return await VerifyAndReadAsync(receipt, binding);
	}

	internal Task SaveAsync(Guid operationId, RunPayrollRequest request, string month, Guid? academicYearId,
		PayrollLockResponse response, IReadOnlyList<PayrollReceiptOutcome> outcomes)
	{
		var fingerprint = Fingerprint(request, month, academicYearId);
		var resultJson = JsonSerializer.Serialize(response);
		var binding = new LockBinding(LockCommand, month, academicYearId, request.PreviewRunId, fingerprint,
			PayrollSubmissionEvidence.Fingerprint(resultJson), outcomes.OrderBy(row => row.EmployeeId).ToArray());
		return receipts.InsertAsync(new PayrollCommandReceipt(guidGenerator.Create(), approvalAccess.TenantId,
			approvalAccess.ActorId, LockCommand, operationId, fingerprint, request.PreviewRunId, resultJson,
			PayrollCommandReceipt.ScopedBindingVersion, JsonSerializer.Serialize(binding)));
	}

	internal async Task<PayrollLockResponse?> GetResultAsync(Guid operationId)
	{
		await revisions.LockAsync();
		var receipt = await FindReceiptAsync(operationId);
		return receipt is null ? null : await VerifyAndReadAsync(receipt, ReadBinding(receipt));
	}

	private Task<PayrollCommandReceipt?> FindReceiptAsync(Guid operationId) =>
		receipts.FindAsync(x => x.TenantId == approvalAccess.TenantId && x.ActorId == approvalAccess.ActorId
			&& x.Command == LockCommand && x.Key == operationId);

	private async Task<PayrollLockResponse> VerifyAndReadAsync(PayrollCommandReceipt receipt, LockBinding binding)
	{
		var response = ReadResponse(receipt);
		var outcomes = binding.Outcomes;
		if (outcomes.Length == 0 || outcomes.Any(row => row is null || row.EmployeeId == Guid.Empty ||
			 !Enum.IsDefined(row.Kind) || (row.Kind == PayrollReceiptOutcomeKind.Issued) != (row.Document is not null)) ||
			outcomes.Select(row => row.EmployeeId).Distinct().Count() != outcomes.Length ||
			outcomes.Count(row => row.Kind == PayrollReceiptOutcomeKind.Issued) != response.EmployeesProcessed ||
			outcomes.Count(row => row.Kind == PayrollReceiptOutcomeKind.Skipped) != response.EmployeesSkipped ||
			outcomes.Count(row => row.Kind == PayrollReceiptOutcomeKind.Failed) != response.EmployeesFailed)
			throw Invalid();

		await EnsureEmployeeScopeAsync(outcomes.Select(row => row.EmployeeId).ToArray());
		await VerifyDocumentsAsync(binding.Month, outcomes);
		return response;
	}

	internal async Task VerifyDocumentsAsync(string month, IReadOnlyList<PayrollReceiptOutcome> outcomes)
	{
		var issued = outcomes.Where(row => row.Document != null).ToArray();
		var ids = issued.Select(row => row.Document!.Id).ToArray();
		if (ids.Length > 0)
		{
			var query = await documents.GetQueryableAsync();
			var tenantId = approvalAccess.TenantId;
			var saved = await queries.ToListAsync(query.Where(doc => doc.TenantId == tenantId && doc.MonthYear == month &&
				Enumerable.Contains(ids, doc.Id))
				.Select(doc => new { doc.Id, doc.EmployeeId, doc.Sha256, doc.CorrectionBasisVersion, doc.CorrectionBasisJson }));
			var byId = saved.ToDictionary(doc => doc.Id);
			foreach (var row in issued)
			{
				var expected = row.Document!;
				if (!byId.TryGetValue(expected.Id, out var doc) || doc.EmployeeId != row.EmployeeId ||
				    expected != PayrollReceiptDocument.From(doc.Id, doc.Sha256, doc.CorrectionBasisVersion, doc.CorrectionBasisJson))
					throw Invalid();
			}
		}

	}

	private async Task EnsureEmployeeScopeAsync(Guid[] ids)
	{
		var employees = await scopedEmployees.GetScopedEmployeeQueryAsync(includeUnknownStageEmployees: false);
		var visible = await queries.ToListAsync(employees.Where(employee => Enumerable.Contains(ids, employee.Id)).Select(employee => employee.Id));
		if (visible.Distinct().Count() != ids.Length)
			throw new AbpAuthorizationException();
	}

	private static PayrollLockResponse ReadResponse(PayrollCommandReceipt receipt) =>
		ReadJson<PayrollLockResponse>(receipt.ResultJson);

	private static LockBinding ReadBinding(PayrollCommandReceipt receipt)
	{
		if (receipt.BindingVersion != PayrollCommandReceipt.ScopedBindingVersion)
			throw Invalid();
		var binding = ReadJson<LockBinding>(receipt.BindingJson);
		if (binding.Command != LockCommand || binding.SourceId != receipt.ResultId ||
			binding.SourceId == Guid.Empty || string.IsNullOrWhiteSpace(binding.Month) || binding.Outcomes is null ||
			binding.CommandFingerprint != receipt.Fingerprint ||
			binding.ResultDigest != PayrollSubmissionEvidence.Fingerprint(receipt.ResultJson))
			throw Invalid();
		return binding;
	}

	private static T ReadJson<T>(string? json) where T : class
	{
		if (string.IsNullOrWhiteSpace(json)) throw Invalid();
		try { return JsonSerializer.Deserialize<T>(json) ?? throw Invalid(); }
		catch (JsonException) { throw Invalid(); }
	}

	private static void EnsureFingerprint(PayrollCommandReceipt receipt, RunPayrollRequest request, string month, Guid? academicYearId)
	{
		if (receipt.Fingerprint != Fingerprint(request, month, academicYearId))
			throw new BusinessException("PAYROLL_COMMAND_KEY_CONFLICT");
	}

	private static string Fingerprint(RunPayrollRequest request, string month, Guid? academicYearId) =>
		request.BankAccountId.HasValue ? PayrollSubmissionEvidence.Fingerprint(new
		{
			Month = month, AcademicYearId = academicYearId, request.PreviewRunId,
			EmployeeIds = request.EmployeeIds?.Distinct().OrderBy(id => id).ToArray(),
			Reason = request.SectionReviewOverrideReason?.Trim(), request.BankAccountId
		}) : PayrollSubmissionEvidence.Fingerprint(new
		{
			Month = month,
			AcademicYearId = academicYearId,
			request.PreviewRunId,
			EmployeeIds = request.EmployeeIds?.Distinct().OrderBy(id => id).ToArray(),
			Reason = request.SectionReviewOverrideReason?.Trim()
		});

	internal static BusinessException Invalid() => new("PAYROLL_COMMAND_RECEIPT_INVALID");

	private sealed record LockBinding(string Command, string Month, Guid? AcademicYearId, Guid SourceId,
		string CommandFingerprint, string ResultDigest, PayrollReceiptOutcome[] Outcomes);
}

internal enum PayrollReceiptOutcomeKind { Issued = 1, Skipped = 2, Failed = 3 }

internal sealed record PayrollReceiptOutcome(Guid EmployeeId, PayrollReceiptOutcomeKind Kind, PayrollReceiptDocument? Document);

internal sealed record PayrollReceiptDocument(Guid Id, string Sha256, int? BasisVersion, Guid? RootDocumentId, string? BasisDigest)
{
	internal static PayrollReceiptDocument From(PayslipDocument document) =>
		From(document.Id, document.Sha256, document.CorrectionBasisVersion, document.CorrectionBasisJson);

	internal static PayrollReceiptDocument From(Guid id, string sha256, int? version, string? basis)
	{
		if (id == Guid.Empty || string.IsNullOrWhiteSpace(sha256))
			throw PayrollLockReceipts.Invalid();
		if (version is null && basis is null)
			return new(id, sha256, null, null, null);

		try
		{
			var evidence = FrozenPayrollAttendanceBasis.Read(version, basis);
			if (evidence?.RootSourceDocumentId is not Guid rootId || rootId == Guid.Empty)
				throw PayrollLockReceipts.Invalid();
			return new(id, sha256, version, rootId, PayrollSubmissionEvidence.Fingerprint(evidence));
		}
		catch (BusinessException) { throw PayrollLockReceipts.Invalid(); }
	}
}
