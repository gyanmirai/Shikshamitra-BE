using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public sealed record TransportDiscontinuationInput(Guid AcademicYearId, Guid AssignmentId, DateOnly LastServiceDate,
	string Reason, Guid RequestId, string? PreviewToken = null);

public sealed record TransportDiscontinuationResult(Guid AssignmentId, DateOnly LastServiceDate, DateOnly EffectiveEndDate,
	bool CanConfirm, string FinanceStatus, int CancelledInstallmentCount, decimal CancelledAmount,
	int RetainedInstallmentCount, decimal RetainedAmount, string? ReviewMessage, string? BlockedReason, string? PreviewToken = null);

public sealed record TransportProfileDiscontinuationDto(DateOnly LastServiceDate, string? FinanceStatus,
	int? RetainedInstallmentCount, string? ReviewMessage);

public interface ITransportStudentDiscontinuationAppService
{
	Task<TransportDiscontinuationResult> PreviewAsync(Guid studentId, TransportDiscontinuationInput input);
	Task<TransportDiscontinuationResult> ConfirmAsync(Guid studentId, TransportDiscontinuationInput input);
}
