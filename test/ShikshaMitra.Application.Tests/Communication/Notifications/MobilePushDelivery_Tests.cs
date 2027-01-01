using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Entities.Events;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication.Notifications;

public sealed class MobilePushDelivery_Tests : IDisposable
{
	private readonly string _file = Path.GetTempFileName();
	private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

	[Fact]
	public void All_events_mode_includes_future_module_events_and_respects_tenant_and_user()
	{
		var tenant = Guid.NewGuid(); var user = Guid.NewGuid();
		var values = new Dictionary<string, string?> {
			["Notifications:MobilePush:Enabled"] = "true", ["Notifications:MobilePush:ProjectId"] = "stage-test",
			["Notifications:MobilePush:CredentialPath"] = _file, ["Notifications:MobilePush:TenantIds:0"] = tenant.ToString(),
			["Notifications:MobilePush:RecipientUserIds:0"] = user.ToString(), ["Notifications:MobilePush:AllEvents"] = "true",
			["Notifications:MobilePush:EventKeys:0"] = StudentNotificationEventKeys.AbsenceRecorded
		};
		var config = new FcmConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
		foreach (var eventKey in new[] { "Transport.RequestMessage", "Communication.Announcement", "Finance.FeeDue", "Future.Module.Event" })
			config.Read(tenant, user, eventKey).ShouldNotBeNull();
		config.Read(Guid.NewGuid(), user, "Future.Module.Event").ShouldBeNull();
		config.Read(tenant, Guid.NewGuid(), "Future.Module.Event").ShouldBeNull();
	}

	[Fact]
	public async Task Every_direct_inbox_source_enqueues_each_active_installation_and_existing_dispatches_are_not_duplicated()
	{
		var tenantId = Guid.NewGuid(); var user = Guid.NewGuid(); var student = Guid.NewGuid(); var source = Guid.NewGuid();
		var tenant = Substitute.For<ICurrentTenant>(); tenant.Id.Returns(tenantId);
		var config = new FcmConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
			["Notifications:MobilePush:Enabled"] = "true", ["Notifications:MobilePush:ProjectId"] = "stage-test",
			["Notifications:MobilePush:CredentialPath"] = _file
		}).Build());
		MobilePushSubscription Device(Guid school, Guid owner) => new(Guid.NewGuid(), school, owner, Guid.NewGuid(), "protected-fixture", Now);
		var first = Device(tenantId, user); var second = Device(tenantId, user); var disabled = Device(tenantId, user); disabled.Disable();
		var registrations = Repository(new List<MobilePushSubscription> { first, second, disabled, Device(tenantId, Guid.NewGuid()), Device(Guid.NewGuid(), user) });
		var rows = new List<DirectMobilePushDelivery>();
		var handler = new DirectMobilePushInboxHandler(config, tenant, registrations, Repository(rows), new AsyncQueryableExecuter([]), SimpleGuidGenerator.Instance);
		var items = new[] {
			NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), tenantId, user, source, "Title", "Body", null, null),
			NotificationInboxItem.ForSchoolSchedule(Guid.NewGuid(), tenantId, user, source, "rev", "Title", "Body", "/schedule", student, "guardian"),
			NotificationInboxItem.ForAppointment(Guid.NewGuid(), tenantId, user, student, source, "Title", "Body", "/appointments"),
			NotificationInboxItem.ForSuggestionFeedback(Guid.NewGuid(), tenantId, user, source, "Title", "Body"),
			NotificationInboxItem.ForTransportRequestMessage(Guid.NewGuid(), tenantId, user, student, source, "guardian", "/transport")
		};
		foreach (var item in items) await handler.HandleEventAsync(new EntityCreatedEventData<NotificationInboxItem>(item));
		await handler.HandleEventAsync(new EntityCreatedEventData<NotificationInboxItem>(items[0]));
		var existing = new NotificationInboxItem(Guid.NewGuid(), tenantId, user, Guid.NewGuid(), "Student.Attendance", source, "context", "logical", "Title", "Body", "/attendance", student);
		await handler.HandleEventAsync(new EntityCreatedEventData<NotificationInboxItem>(existing));
		rows.Count.ShouldBe(10);
		foreach (var item in items)
			rows.Where(x => x.InboxItemId == item.Id).Select(x => x.SubscriptionId).ShouldBe(new[] { first.Id, second.Id }, ignoreOrder: true);
		rows.ShouldAllBe(x => x.Status == NotificationDispatchState.Pending && x.TenantId == tenantId);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Two_active_devices_get_independent_dispatches_and_only_the_unchanged_invalid_token_is_disabled(bool refreshed) =>
		VerifyFanoutAsync(refreshed);

	[Theory]
	[InlineData(StudentNotificationEventKeys.AbsenceRecorded, StudentNotificationEventKeys.AttendanceSource)]
	[InlineData(StudentNotificationEventKeys.AbsenceUpdated, StudentNotificationEventKeys.AttendanceSource)]
	[InlineData(StudentNotificationEventKeys.LeaveApproved, StudentNotificationEventKeys.LeaveSource)]
	[InlineData(StudentNotificationEventKeys.LeaveRejected, StudentNotificationEventKeys.LeaveSource)]
	public Task Attendance_event_delivers_the_owned_inbox_id_to_both_installations(string eventKey, string sourceType) =>
		VerifyFanoutAsync(false, eventKey: eventKey, sourceType: sourceType, bothValid: true);

	internal Task VerifyLiveFanoutAsync(FcmSettings settings, string[] tokens, FcmProviderClient provider) =>
		VerifyFanoutAsync(false, settings, tokens, provider);

	private async Task VerifyFanoutAsync(bool refreshed, FcmSettings? liveSettings = null, string[]? liveTokens = null,
		FcmProviderClient? liveProvider = null, string eventKey = StudentNotificationEventKeys.AbsenceRecorded,
		string sourceType = StudentNotificationEventKeys.AttendanceSource, bool bothValid = false)
	{
		var tenantId = Guid.NewGuid(); var userId = Guid.NewGuid();
		var tenant = Substitute.For<ICurrentTenant>(); tenant.Id.Returns(tenantId);
		var clock = Substitute.For<IClock>(); clock.Now.Returns(Now.UtcDateTime);
		var protection = new EphemeralDataProtectionProvider();
		var payloads = new NotificationDispatchPayloadProtector(protection, tenant);
		var config = Configuration(tenantId, userId, liveSettings, eventKey);
		var user = new IdentityUser(userId, "parent", "parent@example.test", tenantId); user.SetIsActive(true);
		MobilePushSubscription Registration(string token, Guid owner, Guid school)
		{
			var installation = Guid.NewGuid();
			var value = protection.CreateProtector("Notifications.MobilePush.Token.v1", school.ToString("N"), owner.ToString("N"), installation.ToString("N")).Protect(token);
			return new(Guid.NewGuid(), school, owner, installation, value, Now);
		}
		var first = Registration(liveTokens?[0] ?? "synthetic-first", userId, tenantId);
		var secondToken = bothValid ? "synthetic-second" : "synthetic-invalid";
		var second = Registration(liveTokens?[1] ?? secondToken, userId, tenantId);
		var disabled = Registration("synthetic-disabled", userId, tenantId); disabled.Disable();
		var otherUser = Registration("synthetic-other", Guid.NewGuid(), tenantId);
		var otherSchool = Registration("synthetic-school", userId, Guid.NewGuid());
		var registrations = Repository(new List<MobilePushSubscription> { first, second, disabled, otherUser, otherSchool });
		var intent = new NotificationIntent(Guid.NewGuid(), tenantId, Guid.NewGuid(), 1, eventKey,
			sourceType, Guid.NewGuid(), "1", "intent-dedup", Now, Now, "[]", "[]", Now.AddHours(1));
		Set(intent, nameof(NotificationIntent.Status), NotificationIntentState.AwaitingDelivery);
		var recipient = new NotificationRecipientRefDto("Guardian", Guid.NewGuid(), "mother", userId);
		var source = new NotificationRecipientRefDto("Student", recipient.StudentId);
		var key = new NotificationDispatchPayloadKey(tenantId, Guid.NewGuid(), intent.Id, Guid.NewGuid(), CommunicationChannelType.InApp, "hash");
		var original = new NotificationDispatch(key.DispatchId, tenantId, intent.Id, key.TemplateRevisionId, "{}", "context", key.Channel,
			"fingerprint", payloads.Protect(key, new(source, recipient, "association", userId.ToString("N"), "Private content", "Private student details",
				"https://school.example.test/attendance", "en", null)), key.ContentHash, "original-dedup", Now, Now.AddMinutes(10));
		original.BindPlanningEvidence(Guid.NewGuid(), Guid.NewGuid(), null);
		var item = new NotificationInboxItem(Guid.NewGuid(), tenantId, userId, original.Id, intent.SourceType, intent.SourceId, "context", "logical",
			"Private content", "Private student details", "/attendance", recipient.StudentId);
		var dispatchRows = new List<NotificationDispatch>();
		var evidenceRows = new List<CommunicationRecipientSnapshot>();
		var queries = new AsyncQueryableExecuter([]);
		var dispatches = Repository(dispatchRows);
		var fanout = new MobilePushDispatchFanout(config, queries, registrations, dispatches, Repository(evidenceRows), payloads, SimpleGuidGenerator.Instance);
		await fanout.EnqueueAsync(tenantId, intent, original, item, Now, default);
		dispatchRows.Count.ShouldBe(2); evidenceRows.Count.ShouldBe(2);
		dispatchRows.Select(x => x.DeduplicationKey).Distinct().Count().ShouldBe(2);
		dispatchRows.ShouldAllBe(x => x.Channel == CommunicationChannelType.MobilePush);
		dispatchRows.Select(x => payloads.Unprotect(x).Destination).ShouldBe(new[] { first.Id.ToString("N"), second.Id.ToString("N") }, ignoreOrder: true);
		var handler = new Handler { BeforeSend = token => {
			if (refreshed && token == "synthetic-invalid") second.ConcurrencyStamp = "new-registration-stamp";
		} };
		var provider = liveProvider ?? Provider(handler);
		var units = Substitute.For<IUnitOfWorkManager>();
		IUnitOfWork? active = null;
		units.Current.Returns(_ => active);
		units.Begin(Arg.Any<AbpUnitOfWorkOptions>(), true).Returns(_ => {
			var unit = Substitute.For<IUnitOfWork>();
			active = unit;
			unit.When(x => x.Dispose()).Do(_ => active = null);
			return unit;
		});
		var targets = new MobilePushDispatchTargets(config, registrations, Repository(new List<NotificationInboxItem> { item }), queries);
		var sender = new MobilePushNotificationChannelSender(tenant, units, clock, config, provider, targets, payloads, protection,
			Substitute.For<INotificationPersonalWriteLock>(), dispatches, Repository(new List<NotificationIntent> { intent }), registrations,
			Repository(new List<IdentityUser> { user }), queries);
		foreach (var row in dispatchRows)
		{
			var lease = Guid.NewGuid();
			Set(row, nameof(NotificationDispatch.Status), NotificationDispatchState.Processing);
			Set(row, nameof(NotificationDispatch.LeaseId), lease);
			Set(row, nameof(NotificationDispatch.LeaseExpiresAt), Now.AddMinutes(5));
			Set(row, nameof(NotificationDispatch.AttemptNumber), 1);
			row.BeginIo(lease, Now, Guid.NewGuid());
			var destination = payloads.Unprotect(row).Destination!;
			var result = await sender.SendAsync(new(row.Id, row.DeduplicationKey, Guid.Empty, row.Channel, destination, null, "private", null, "en", 1,
				TemplateRevisionId: row.TemplateRevisionId, Recipient: recipient), default);
			result.Acceptance.ShouldBe(liveProvider != null || bothValid || destination == first.Id.ToString("N")
				? NotificationProviderAcceptance.Accepted : NotificationProviderAcceptance.Rejected, result.ErrorCode);
		}
		if (liveProvider == null)
		{
			handler.Tokens.ShouldBe(new[] { "synthetic-first", secondToken }, ignoreOrder: true);
			handler.Payloads.ShouldAllBe(x => !x.Contains("Private student details", StringComparison.Ordinal));
			foreach (var body in handler.Payloads)
			{
				using var json = JsonDocument.Parse(body);
				var message = json.RootElement.GetProperty("message");
				message.GetProperty("data").GetProperty("notificationId").GetString().ShouldBe(item.Id.ToString("D"));
				var android = message.GetProperty("android").GetProperty("notification");
				android.GetProperty("tag").GetString().ShouldBe(item.Id.ToString("N"));
				android.GetProperty("channel_id").GetString().ShouldBe("gyanmirai_school_updates");
			}
		}
		first.IsEnabled.ShouldBeTrue(); second.IsEnabled.ShouldBe(liveProvider != null || refreshed || bothValid);
		otherUser.IsEnabled.ShouldBeTrue(); otherSchool.IsEnabled.ShouldBeTrue();
	}

	[Theory]
	[InlineData(429, "FcmRateLimited")]
	[InlineData(503, "FcmUnavailable")]
	[InlineData(500, "FcmInternal")]
	public async Task Fcm_temporary_rejections_are_retryable_and_honor_retry_after(int status, string code)
	{
		var handler = new Handler { OverrideStatus = (HttpStatusCode)status };
		var response = await Provider(handler).SendAsync(new("stage-test", _file), "synthetic-first", Guid.NewGuid(), 60, default);
		response.Outcome.IsTransient.ShouldBeTrue(); response.Outcome.ErrorCode.ShouldBe(code);
		response.Outcome.RetryAfter.ShouldBe(TimeSpan.FromSeconds(120)); response.InvalidToken.ShouldBeFalse();
	}

	private FcmConfiguration Configuration(Guid tenant, Guid user, FcmSettings? settings = null,
		string eventKey = StudentNotificationEventKeys.AbsenceRecorded) => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
		["Notifications:MobilePush:Enabled"] = "true", ["Notifications:MobilePush:ProjectId"] = settings?.ProjectId ?? "stage-test",
		["Notifications:MobilePush:CredentialPath"] = settings?.CredentialPath ?? _file, ["Notifications:MobilePush:TenantIds:0"] = tenant.ToString(),
		["Notifications:MobilePush:RecipientUserIds:0"] = user.ToString(), ["Notifications:MobilePush:EventKeys:0"] = eventKey
	}).Build());

	private static IRepository<T, Guid> Repository<T>(List<T> rows) where T : class, IEntity<Guid>
	{
		var repository = Substitute.For<IRepository<T, Guid>>();
		repository.GetQueryableAsync().Returns(_ => rows.AsQueryable());
		repository.InsertAsync(Arg.Any<T>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(call => {
			var row = call.Arg<T>(); rows.Add(row); return row;
		});
		return repository;
	}
	private static FcmProviderClient Provider(Handler handler)
	{
		var auth = Substitute.For<IFcmAccessTokenSource>();
		auth.GetAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<string?>()).Returns("synthetic-oauth");
		var http = Substitute.For<IHttpClientFactory>();
		http.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler, false));
		return new(http, auth);
	}
	private sealed class Handler : HttpMessageHandler
	{
		public List<string> Tokens { get; } = [];
		public List<string> Payloads { get; } = [];
		public HttpStatusCode? OverrideStatus { get; init; }
		public Action<string>? BeforeSend { get; init; }
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			request.RequestUri!.AbsoluteUri.ShouldBe("https://fcm.googleapis.com/v1/projects/stage-test/messages:send");
			request.Headers.Authorization!.Parameter.ShouldBe("synthetic-oauth");
			var body = await request.Content!.ReadAsStringAsync(cancellationToken); Payloads.Add(body);
			using var json = JsonDocument.Parse(body); var token = json.RootElement.GetProperty("message").GetProperty("token").GetString()!; Tokens.Add(token);
			BeforeSend?.Invoke(token);
			if (OverrideStatus is { } status)
			{
				var response = new HttpResponseMessage(status) { Content = new StringContent("{}") };
				response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(120)); return response;
			}
			return token == "synthetic-invalid" ? new(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":{"details":[{"@type":"type.googleapis.com/google.firebase.fcm.v1.FcmError","errorCode":"UNREGISTERED"}]}}""") } :
				new(HttpStatusCode.OK) { Content = new StringContent("""{"name":"projects/stage-test/messages/123"}""") };
		}
	}
	private static void Set<T>(T row, string property, object value) => typeof(T).GetProperty(property)!.SetValue(row, value);
	public void Dispose() => File.Delete(_file);
}
