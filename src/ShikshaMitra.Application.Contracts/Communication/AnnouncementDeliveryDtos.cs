using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Communication;

public class AnnouncementDeliveryListRequest : PagedResultRequestDto
{
	public Guid AcademicYearId { get; set; }
	public string Status { get; set; } = "Failed";
	public string? Search { get; set; }
}

public sealed class AnnouncementDeliveryRowDto
{
	public Guid Id { get; set; }
	public string RecipientName { get; set; } = "";
	public string? StudentName { get; set; }
	public string RecipientType { get; set; } = "";
	public string? GrNumber { get; set; }
	public string? ClassName { get; set; }
	public string? DivisionName { get; set; }
	public CommunicationChannelType Channel { get; set; }
	public CommunicationDeliveryStatus Status { get; set; }
	public DateTimeOffset? SentAt { get; set; }
	public string? FailureReason { get; set; }
	public bool CanRetry { get; set; }
	public int AttemptNumber { get; set; }
}

public sealed class AnnouncementDeliveryListResult(long totalCount, IReadOnlyList<AnnouncementDeliveryRowDto> items, int retryableCount)
	: PagedResultDto<AnnouncementDeliveryRowDto>(totalCount, items)
{
	public int RetryableCount { get; set; } = retryableCount;
}

public sealed class AnnouncementRetryRequest
{
	public Guid? AttemptId { get; set; }
}
