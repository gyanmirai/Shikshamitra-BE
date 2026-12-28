using System;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Transport;

public class TransportCancellationPreviewInput
{
	[Required] public Guid AcademicYearId { get; set; }
	[Required] public DateOnly LastServiceDate { get; set; }
}

public class TransportCancellationCreateInput : TransportCancellationPreviewInput
{
	[Required, StringLength(500)] public string Reason { get; set; } = string.Empty;
	[Required] public Guid RequestId { get; set; }
}

public class TransportCancellationListInput : PagedResultRequestDto
{
	public Guid AcademicYearId { get; set; }
	public Guid? AcademicMediumId { get; set; }
	public string? Status { get; set; }
	public string? Search { get; set; }
}

public class TransportCancellationDecisionInput
{
	[Required] public string Status { get; set; } = string.Empty;
	public DateOnly? EffectiveLastServiceDate { get; set; }
	[StringLength(500)] public string? Remarks { get; set; }
	public string? PreviewToken { get; set; }
}

public record TransportCancellationPreviewDto(Guid AcademicYearId, DateOnly LastServiceDate, string FinanceStatus,
	decimal? FinanceOutstanding, decimal? FinanceCancelledAmount, decimal? FinancePrepaidCredit,
	string? PreviewToken = null, bool CanApprove = false);

public record TransportCancellationDto(Guid Id, Guid StudentId, Guid AcademicYearId, Guid AcademicMediumId,
	string StudentName, Guid MemberId, Guid AssignmentId, DateOnly RequestedLastServiceDate, string Reason,
	string Status, DateTime CreatedAt, DateTime? ReviewedAt, Guid? ReviewedById, string? Remarks,
	DateOnly? EffectiveLastServiceDate, string FinanceStatus, decimal? FinanceOutstanding,
	decimal? FinanceCancelledAmount, decimal? FinancePrepaidCredit);

public class TransportRequestMessageInput
{
	[Required] public Guid ClientMessageId { get; set; }
	[Required, StringLength(2000)] public string Text { get; set; } = string.Empty;
}

public record TransportRequestMessageDto(Guid Id, Guid RequestId, Guid SenderId, string SenderName,
	string SenderRole, string Text, DateTime CreatedAt, bool IsUnread = false);

public class TransportRequestMessagePageDto(long totalCount, System.Collections.Generic.IReadOnlyList<TransportRequestMessageDto> items,
	long unreadCount) : PagedResultDto<TransportRequestMessageDto>(totalCount, items)
{
	public long UnreadCount { get; set; } = unreadCount;
}
