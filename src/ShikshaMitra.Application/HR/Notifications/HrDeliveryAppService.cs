using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.AttendanceAndLeaves;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Volo.Abp.Validation;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Notification;

namespace ShikshaMitra.HR.Notifications;

[RemoteService(false), Authorize(Permission.View)]
public class HrDeliveryAppService(HrNotificationAccess access, HrNotificationCatalogue catalogue,
	IRepository<NotificationIntent, Guid> intents, IRepository<NotificationDispatch, Guid> dispatches,
	IRepository<NotificationInfo, Guid> attendance, Lazy<HrDeliveryRetryService> retries, IConfiguration settings,
	IClock clock) : ApplicationService, IHrDeliveryAppService
{
	public virtual async Task<HrDeliveryPage> GetAsync(HrDeliveryQuery input, CancellationToken cancellationToken)
	{
		var school = await access.RequireSchoolAsync();
		if (input.Source is not ("events" or "attendance" or "all") ||
			input.Channel is not ("email" or "inApp" or "all") ||
			input.Status is not ("all" or "attention" or "pending" or "processing" or "accepted" or
				"delivered" or "read" or "cancelled" or "uncertain" or "failed"))
			throw new AbpValidationException("Choose valid delivery filters.");

		var keys = catalogue.GetAll().Select(x => x.EventKey).ToArray();
		var history = HrDeliveryHistory.Query(school, keys, new DateTimeOffset(clock.Now.ToUniversalTime()),
			await intents.GetQueryableAsync(), await dispatches.GetQueryableAsync(), await attendance.GetQueryableAsync());
		// Fixed-cardinality groups provide school totals and filtered counts in one round trip.
		var groups = await AsyncExecuter.ToListAsync(history.GroupBy(x => new { x.Source, x.Status, x.Channel })
			.Select(g => new { g.Key.Source, g.Key.Status, g.Key.Channel, Count = g.LongCount(), Oldest = g.Min(x => x.QueuedAt) }),
			cancellationToken);
		long Count(string status) => groups.Where(g => g.Status == status).Sum(g => g.Count);
		var health = new HrDeliveryHealth(Count("pending"), Count("processing"), Count("failed"), Count("uncertain"),
			groups.Where(g => g.Status == "pending").Min(g => (DateTimeOffset?)g.Oldest), EventsEnabled(school), WorkersEnabled);

		var filtered = history;
		var counts = groups.AsEnumerable();
		if (input.Source != "all")
		{
			var isAttendance = input.Source == "attendance";
			filtered = filtered.Where(x => (x.Source == "attendance") == isAttendance);
			counts = counts.Where(x => (x.Source == "attendance") == isAttendance);
		}
		if (input.Channel != "all")
		{
			filtered = filtered.Where(x => x.Channel == input.Channel);
			counts = counts.Where(x => x.Channel == input.Channel);
		}
		if (input.Status != "all")
		{
			string[] statuses = input.Status == "attention" ? ["failed", "uncertain"] : [input.Status];
			filtered = filtered.Where(x => statuses.Contains(x.Status));
			counts = counts.Where(x => statuses.Contains(x.Status));
		}
		var total = counts.Sum(x => x.Count);
		if (input.SkipCount >= total) return new(total, [], health);
		var ordered = input.Status == "pending" ? filtered.OrderBy(x => x.QueuedAt) : filtered.OrderByDescending(x => x.QueuedAt);
		var page = await AsyncExecuter.ToListAsync(ordered.ThenBy(x => x.Id).ThenBy(x => x.Source)
			.Skip(input.SkipCount).Take(input.MaxResultCount), cancellationToken);
		return new(total, page.Select(x => x.ToRow(x.Source == "attendance" ? WorkersEnabled : EventEmailEnabled(school))).ToArray(), health);
	}

	[Authorize(Permission.Add), UnitOfWork(true)]
	public virtual async Task RetryAsync(Guid id, HrDeliveryRetry input, CancellationToken cancellationToken)
	{
		var school = await access.RequireSchoolAsync();
		if (id == Guid.Empty || string.IsNullOrWhiteSpace(input.RetryToken) || input.RetryToken.Length > 64)
			throw new AbpValidationException("Refresh delivery history before retrying.");
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		if (input.Source == "attendance" && WorkersEnabled)
		{
			var mail = await AsyncExecuter.SingleOrDefaultAsync((await attendance.GetQueryableAsync())
				.Where(x => x.TenantId == school && x.Id == id), cancellationToken);
			if (mail == null || !mail.TryRequestRetry(input.RetryToken, now.UtcDateTime))
				throw new BusinessException(NotificationErrorCodes.RetryRequiresReview);
			await attendance.UpdateAsync(mail, autoSave: true, cancellationToken: cancellationToken);
			return;
		}
		if (input.Source != "dispatch" || !EventEmailEnabled(school))
			throw new BusinessException(NotificationErrorCodes.RetryRequiresReview);
		await retries.Value.RequestAsync(school, id, input.RetryToken, now, cancellationToken);
	}

	private bool WorkersEnabled => settings.GetValue("BackgroundWorkers:IsEnabled", true);
	private bool EventsEnabled(Guid school) => WorkersEnabled && NotificationQueueWorkerConfiguration.IsEnabled(settings)
		&& !NotificationQueueWorkerConfiguration.IsSchoolPaused(settings, school);

	private bool EventEmailEnabled(Guid school) => EventsEnabled(school) &&
		!NotificationQueueWorkerConfiguration.ReadPausedChannels(settings, school).Contains(CommunicationChannelType.Email);
}
