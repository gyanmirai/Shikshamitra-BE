using System;

namespace ShikshaMitra.Transport;

public sealed record TransportStudentFeeDiscontinuationV1(Guid TenantId, Guid AcademicYearId, Guid StudentId,
	Guid AssignmentId, Guid RequestId, DateOnly LastServiceDate, string Reason);

public sealed record TransportDiscontinuationFinanceOutcome(string Status, int CancelledInstallmentCount,
	decimal CancelledAmount, int RetainedInstallmentCount, decimal RetainedAmount, string? ReviewMessage = null,
	string? BlockedReason = null);

public sealed record TransportAssignmentDiscontinuation(Guid RequestId, Guid ActorId, string CommandHash,
	DateOnly LastServiceDate, DateTime RecordedAt, string Reason, TransportDiscontinuationFinanceOutcome Finance);
