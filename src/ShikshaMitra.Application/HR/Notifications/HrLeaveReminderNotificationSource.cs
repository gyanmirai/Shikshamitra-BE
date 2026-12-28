using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;
using static ShikshaMitra.HR.Notifications.HrNotificationSnapshots;

namespace ShikshaMitra.HR.Notifications;

/// <summary>Reminds approvers once when a leave request is still undecided shortly before it starts.</summary>
[RemoteService(false), ExposeServices(typeof(INotificationDueSource), typeof(HrLeaveReminderNotificationSource))]
public sealed class HrLeaveReminderNotificationSource(ICurrentTenant tenant, NotificationSchoolTimeZone schoolZone,
	IRepository<EmployeeLeave, Guid> leaves, IRepository<Employee, Guid> employees, IRepository<NotificationRule, Guid> rules,
	IAbpLazyServiceProvider services, IAsyncQueryableExecuter queries)
	: INotificationDueSource, INotificationSourceDefinition, ITransientDependency
{
	private const int DaysBeforeStart = 2;
	private const int ReminderHour = 8;
	// Approvers were already told about the request when it was submitted.
	private static readonly TimeSpan QuietAfterRequest = TimeSpan.FromHours(24);

	public string SourceType => LeaveReminderSource;
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { LeavePendingReminder });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;
	public IReadOnlyCollection<string> ScheduledEventKeys => EventKeys;

	public async Task<NotificationDueSourcePage> ReadPageAsync(NotificationDueScanRequest request, CancellationToken cancellationToken)
	{
		if (tenant.Id != request.TenantId || request.PageSize is < 1 or > 100) return new([], null);
		if (!await queries.AnyAsync((await rules.GetQueryableAsync()).Where(x => x.TenantId == request.TenantId && !x.IsDeleted &&
			x.IsEnabled && x.EventKey == LeavePendingReminder), cancellationToken)) return new([], null);
		var zone = await schoolZone.GetAsync(cancellationToken);
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(request.Now, zone).DateTime);
		var last = today.AddDays(DaysBeforeStart);
		var waiting = (await leaves.GetQueryableAsync()).Where(x => x.TenantId == request.TenantId &&
			(x.Status == EmployeeLeaveStatusType.Pending || x.Status == EmployeeLeaveStatusType.Reviewed) &&
			x.StartDateOnly >= today && x.StartDateOnly <= last);
		if (request.Continuation is { } cursor)
		{
			if (!Guid.TryParseExact(cursor, "N", out var previous)) throw new BusinessException(NotificationErrorCodes.StateConflict);
			waiting = waiting.Where(x => x.Id.CompareTo(previous) > 0);
		}
		var page = await queries.ToListAsync(HrLeaveNotificationSource.Facts(waiting, await employees.GetQueryableAsync())
			.Take(request.PageSize + 1), cancellationToken);
		var candidates = new List<NotificationDueSourceCandidate>();
		foreach (var leave in page.Take(request.PageSize))
		{
			var (start, end) = Window(leave, zone);
			if (request.Now >= start && request.Now < end)
				candidates.Add(new(LeavePendingReminder, leave.Id, Revision(leave.Start), new NotificationSourceScopeDto(),
					start, end, NotificationDueTimeMode.FixedOccurrence));
		}
		return new(candidates, page.Count > request.PageSize ? page[request.PageSize - 1].Id.ToString("N") : null);
	}

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		if (tenant.Id != context.TenantId || context.SourceType != SourceType || context.EventKey != LeavePendingReminder ||
			context.DueOccurrenceAt == null) return Unavailable(context);
		var requests = services.LazyGetRequiredService<HrLeaveNotificationSource>();
		var leave = await requests.FindLeaveAsync(context.TenantId, context.SourceId, cancellationToken);
		if (leave is not { IsWaiting: true } || Revision(leave.Start) != context.SourceRevision) return Unavailable(context);
		var (start, end) = Window(leave, await schoolZone.GetAsync(cancellationToken));
		var now = context.CheckedAt ?? context.OccurredAt;
		if (start != context.DueOccurrenceAt || now < start || now >= end) return Unavailable(context);
		return await requests.ForApproversAsync(context, leave, null, end, cancellationToken);
	}

	private static string Revision(DateOnly start) => start.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

	private static (DateTimeOffset Start, DateTimeOffset End) Window(HrLeaveNotificationSource.LeaveFacts leave, TimeZoneInfo zone)
	{
		var planned = Instant(leave.Start.AddDays(-DaysBeforeStart).ToDateTime(new TimeOnly(ReminderHour, 0)), zone);
		var created = leave.CreatedAt.Kind == DateTimeKind.Local ? leave.CreatedAt.ToUniversalTime()
			: DateTime.SpecifyKind(leave.CreatedAt, DateTimeKind.Utc);
		var earliest = new DateTimeOffset(created).Add(QuietAfterRequest);
		return (planned > earliest ? planned : earliest, Instant(leave.Start.AddDays(1).ToDateTime(TimeOnly.MinValue), zone));
	}

	private static DateTimeOffset Instant(DateTime local, TimeZoneInfo zone) =>
		new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone));
}
