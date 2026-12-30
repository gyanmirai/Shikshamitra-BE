using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Data;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Separate settlement evidence keeps the original paid slip and Finance posting intact.</summary>
public sealed record SalaryPaymentException(Guid Id, Guid DocumentId, string Kind, string ProtectedReason,
	Guid OpenedBy, DateTimeOffset OpenedAt, Guid OpeningKey)
{
	public string? Resolution { get; init; }
	public Guid? ResolvedBy { get; init; }
	public DateTimeOffset? ResolvedAt { get; init; }
	public Guid? ResolutionKey { get; init; }
	public string? ProtectedNote { get; init; }
	public string? ProtectedReference { get; init; }
	public DateTimeOffset? PaidAt { get; init; }

	public bool MayResolve(Guid actor, Guid? originalRecorder) =>
		Resolution is null && actor != Guid.Empty && actor != OpenedBy && actor != originalRecorder;

	public string? DisplayReference(Guid school, ISalaryPaymentProtection protection) =>
		ProtectedReference == null ? null : MaskReference(protection.Read(school, Id, "Reference", ProtectedReference));

	public static string? MaskReference(string? reference) => string.IsNullOrWhiteSpace(reference)
		? null : reference.Length <= 4 ? "••••" : $"••••{reference[^4..]}";
}

public partial class SalarySlip
{
	private const string ExceptionHistory = "SalaryPaymentExceptionsV1";

	public static (SalaryPaymentException? Latest, SalaryPaymentException? Confirmed) Settlement(ExtraPropertyDictionary properties)
	{
		var history = ReadHistory(properties);
		return (history.LastOrDefault(), history.LastOrDefault(x => x.Resolution == "CONFIRMED"));
	}

	public static bool HasPendingPaymentException(ExtraPropertyDictionary properties) =>
		Settlement(properties).Latest is { Resolution: null };

	public bool HasPendingPaymentException() => HasPendingPaymentException(ExtraProperties);

	public void EnsureNoPaymentException()
	{
		if (HasPendingPaymentException()) throw PaymentConflict();
	}

	public (SalaryPaymentException Case, bool Changed) OpenPaymentException(Guid id, Guid documentId, Guid key,
		Guid actor, DateTimeOffset now, string kind, string reason, ISalaryPaymentProtection protection)
	{
		if (TenantId is not { } school || actor == Guid.Empty || key == Guid.Empty || id == Guid.Empty || documentId == Guid.Empty ||
			string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500 || kind is not ("RETURNED" or "INCORRECT" or "UNKNOWN") ||
			Status is not (SalarySlipStatus.Finalized or SalarySlipStatus.Paid) || NetSalary <= 0)
			throw PaymentConflict();
		var history = ReadHistory(ExtraProperties);
		var previous = history.SingleOrDefault(x => x.OpeningKey == key || x.ResolutionKey == key);
		if (previous != null)
		{
			if (previous.OpeningKey != key || previous.OpenedBy != actor || previous.DocumentId != documentId ||
				previous.Kind != kind || protection.Read(school, previous.Id, "Reason", previous.ProtectedReason) != reason.Trim())
				throw PaymentConflict();
			return (previous, false);
		}

		if (history.LastOrDefault() is { Resolution: null } || (Status != SalarySlipStatus.Paid && kind != "UNKNOWN"))
			throw PaymentConflict();
		var created = new SalaryPaymentException(id, documentId, kind,
			protection.Protect(school, id, "Reason", reason.Trim()), actor, now, key);
		history.Add(created);
		this.SetProperty(ExceptionHistory, JsonSerializer.Serialize(history));
		return (created, true);
	}

	public (SalaryPaymentException Case, bool Changed) ResolvePaymentException(Guid id, Guid documentId, Guid key,
		Guid actor, DateTimeOffset now, string resolution, string note, string reference, DateTimeOffset? paidAt,
		ISalaryPaymentProtection protection)
	{
		if (TenantId is not { } school || id == Guid.Empty || actor == Guid.Empty || key == Guid.Empty ||
			resolution is not ("CONFIRMED" or "UNPAID") || string.IsNullOrWhiteSpace(note) || note.Trim().Length > 500 ||
			string.IsNullOrWhiteSpace(reference) || reference.Trim().Length > 200 ||
			(resolution == "CONFIRMED") != paidAt.HasValue || paidAt == default(DateTimeOffset))
			throw PaymentConflict();
		if (paidAt > now) throw new BusinessException(HRErrorCodes.SalaryPaymentDateInvalid);
		var history = ReadHistory(ExtraProperties);
		var item = history.SingleOrDefault(x => x.Id == id && x.DocumentId == documentId) ?? throw PaymentConflict();
		if (item.ResolutionKey == key)
		{
			if (item.ResolvedBy != actor || item.Resolution != resolution || item.PaidAt != paidAt ||
				protection.Read(school, id, "Note", item.ProtectedNote!) != note.Trim() ||
				protection.Read(school, id, "Reference", item.ProtectedReference!) != reference.Trim())
				throw PaymentConflict();
			return (item, false);
		}

		if (history[^1] != item || item.Resolution != null || history.Any(x => x.OpeningKey == key || x.ResolutionKey == key) ||
			(Status == SalarySlipStatus.Paid && resolution == "UNPAID")) throw PaymentConflict();
		if (!item.MayResolve(actor, PaymentRecordedBy)) throw new AbpAuthorizationException();
		var closed = item with
		{
			Resolution = resolution, ResolvedBy = actor, ResolutionKey = key, ResolvedAt = now,
			ProtectedNote = protection.Protect(school, id, "Note", note.Trim()),
			ProtectedReference = protection.Protect(school, id, "Reference", reference.Trim()),
			PaidAt = paidAt?.ToUniversalTime()
		};
		history[^1] = closed;
		this.SetProperty(ExceptionHistory, JsonSerializer.Serialize(history));
		if (Status == SalarySlipStatus.Finalized && paidAt.HasValue)
			RecordPayment(paidAt.Value, SalaryPaymentException.MaskReference(reference.Trim())!, actor, key);
		return (closed, true);
	}

	private static List<SalaryPaymentException> ReadHistory(ExtraPropertyDictionary properties)
	{
		if (!properties.TryGetValue(ExceptionHistory, out var value)) return [];
		if (value is not string json || JsonSerializer.Deserialize<List<SalaryPaymentException>>(json) is not { Count: > 0 } cases)
			throw PaymentConflict();
		return cases;
	}

	private static BusinessException PaymentConflict() => new(HRErrorCodes.SalaryPaymentExceptionConflict);
}
