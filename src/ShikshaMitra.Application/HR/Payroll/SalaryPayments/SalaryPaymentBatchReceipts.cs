using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

internal sealed record SalaryPaymentDocument(Guid Id, Guid SalarySlipId, Guid EmployeeId, string? FirstName,
	string? LastName, bool IsOwn, bool IsCurrent)
{
	public string Name => $"{FirstName} {LastName}".Trim();
}

/// <summary>Replays the entire authorized batch, including skipped rows, under the school payroll lock.</summary>
public sealed class SalaryPaymentBatchReceipts(IRepository<PayrollCommandReceipt, Guid> store,
	ISalaryPaymentProtection protection, IGuidGenerator ids) : ITransientDependency
{
	private const string Command = "SALARY_PAYMENT_BATCH";
	private sealed record Outcome(Guid DocumentId, string Result);
	private sealed record Binding(string Request, string Result);
	internal sealed record Batch(Guid School, Guid Actor, Guid Key, string Fingerprint);

	internal Batch Bind(Guid school, Guid actor, string month, RecordSalaryPaymentsDto input,
		IReadOnlyDictionary<Guid, SalaryPaymentDocument> visible)
	{
		if (actor == Guid.Empty || school == Guid.Empty || input.IdempotencyKey == Guid.Empty ||
			string.IsNullOrWhiteSpace(input.Reference) || input.Reference.Trim().Length > 200 ||
			input.DocumentIds.Count is < 1 or > SalaryPaymentLimits.MaxSelection)
			throw Conflict();
		// Rebuild the authorized scope on every retry. Never persist staff names or raw payment references here.
		var request = JsonSerializer.Serialize(new
		{
			actor, month, input.IdempotencyKey, paidAt = input.PaidAt.UtcDateTime, reference = input.Reference.Trim(),
			documents = input.DocumentIds.Select(id =>
			{
				var row = visible.GetValueOrDefault(id);
				return new { id, slip = row?.SalarySlipId, employee = row?.EmployeeId, own = row?.IsOwn, current = row?.IsCurrent };
			})
		});
		return new Batch(school, actor, input.IdempotencyKey, protection.BatchFingerprint(school, request));
	}

	internal async Task<RecordSalaryPaymentsResultDto?> ReplayAsync(Batch batch,
		IReadOnlyDictionary<Guid, SalaryPaymentDocument> visible)
	{
		var saved = await store.FindAsync(x => x.TenantId == batch.School && x.ActorId == batch.Actor &&
			x.Command == Command && x.Key == batch.Key);
		if (saved == null) return null;
		if (saved.Fingerprint != batch.Fingerprint || saved.ResultId != batch.Key ||
			saved.BindingVersion != PayrollCommandReceipt.ScopedBindingVersion || saved.BindingJson == null)
			throw Conflict();
		try
		{
			if (JsonSerializer.Deserialize<Binding>(saved.BindingJson) != BindResult(batch, saved.ResultJson))
				throw Conflict();
			var outcomes = JsonSerializer.Deserialize<List<Outcome>>(saved.ResultJson) ?? throw Conflict();
			return new(outcomes.Select(row => new SalaryPaymentResultDto(row.DocumentId,
				row.Result == SalaryPaymentOutcomes.NotAvailable ? null : visible[row.DocumentId].Name, row.Result)).ToList());
		}
		catch (JsonException) { throw Conflict(); }
	}

	internal Task RecordAsync(Batch batch, List<SalaryPaymentResultDto> results)
	{
		var json = JsonSerializer.Serialize(results.Select(row => new Outcome(row.DocumentId, row.Outcome)));
		return store.InsertAsync(new PayrollCommandReceipt(ids.Create(), batch.School, batch.Actor, Command, batch.Key,
			batch.Fingerprint, batch.Key, json, PayrollCommandReceipt.ScopedBindingVersion,
			JsonSerializer.Serialize(BindResult(batch, json))));
	}

	private Binding BindResult(Batch batch, string resultJson) =>
		new(batch.Fingerprint, protection.BatchFingerprint(batch.School, batch.Fingerprint + resultJson));

	private static BusinessException Conflict() => new(HRErrorCodes.SalaryPaymentExceptionConflict);
}
