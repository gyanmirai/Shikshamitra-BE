using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Notifications;

public interface IHrDeliveryAppService : IApplicationService
{
	Task<HrDeliveryPage> GetAsync(HrDeliveryQuery input, CancellationToken cancellationToken);
	Task RetryAsync(Guid id, HrDeliveryRetry input, CancellationToken cancellationToken);
}

public sealed class HrDeliveryQuery
{
	[Range(0, int.MaxValue)]
	public int SkipCount { get; set; }
	[Range(1, 100)]
	public int MaxResultCount { get; set; } = 20;
	public string Source { get; set; } = "all";
	public string Channel { get; set; } = "all";
	public string Status { get; set; } = "all";
}

public sealed record HrDeliveryRetry(string Source, string RetryToken);
public sealed record HrDeliveryPage(long TotalCount, IReadOnlyList<HrDeliveryRow> Items, HrDeliveryHealth Health);
public sealed record HrDeliveryHealth(long Pending, long Processing, long Failed, long Uncertain,
	DateTimeOffset? OldestPendingAt, bool EventsEnabled, bool AttendanceEnabled);
public sealed record HrDeliveryRow(Guid Id, string Source, string EventKey, string? Channel, string Status,
	DateTimeOffset QueuedAt, int Attempts, string Detail, string? Recipient, string? RetryToken);
