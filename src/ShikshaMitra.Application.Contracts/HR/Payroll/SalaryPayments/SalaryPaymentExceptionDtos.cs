using System;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Auditing;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

public record OpenSalaryPaymentExceptionDto
{
	public Guid DocumentId { get; init; }
	public Guid IdempotencyKey { get; init; }
	[Required, StringLength(10)] public string Kind { get; init; } = string.Empty;
	[Required, StringLength(500), DisableAuditing] public string Reason { get; init; } = string.Empty;
}

public record ResolveSalaryPaymentExceptionDto
{
	public Guid DocumentId { get; init; }
	public Guid IdempotencyKey { get; init; }
	[Required, StringLength(10)] public string Resolution { get; init; } = string.Empty;
	[Required, StringLength(500), DisableAuditing] public string ResolutionNote { get; init; } = string.Empty;
	[Required, StringLength(200), DisableAuditing] public string Reference { get; init; } = string.Empty;
	public DateTimeOffset? PaidAt { get; init; }
}

public record SalaryPaymentExceptionDto(Guid Id, string Kind, string Reason, DateTimeOffset OpenedAt,
	bool CanResolve, string? Resolution, string? ResolutionNote, string? Reference, DateTimeOffset? ResolvedAt);
