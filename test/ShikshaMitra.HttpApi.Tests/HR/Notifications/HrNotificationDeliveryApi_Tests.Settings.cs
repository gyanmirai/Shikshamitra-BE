using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Communication.Notifications;
using Shouldly;
using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;

namespace ShikshaMitra.HR.Notifications;

public sealed partial class HrNotificationDeliveryApi_Tests
{
	[HrNotificationPostgresFact]
	public async Task Batch_initializes_once_and_never_applies_part_of_a_stale_or_malformed_request()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var first = await ReadAsync();
		first.Events.ShouldAllBe(x => x.ConcurrencyStamp == null && !x.IsRemoved &&
			x.SampleSubject.Length > 0 && x.SampleMessage.Length > 0 && !x.SampleMessage.Contains("{{"));
		first.Events.Single(x => x.EventKey == LeaveSubmitted).SampleMessage.ShouldContain("Alex Patel");
		var changes = first.Events.Select(x => new HrNotificationChangeDto(x.EventKey, false, false, null)).ToArray();
		await ExpectBatchAsync(admin, new { changes = (object?)null }, HttpStatusCode.BadRequest);
		await ExpectBatchAsync(admin, new { changes = Array.Empty<object>() }, HttpStatusCode.BadRequest);
		await ExpectBatchAsync(admin, new { changes = new[] { changes[0], changes[0] } }, HttpStatusCode.BadRequest);
		await ExpectBatchAsync(admin, new { changes = changes.Append(changes[0]) }, HttpStatusCode.BadRequest);
		await ExpectBatchAsync(admin, new { changes = new[] { new { eventKey = LeaveApproved, enabled = true } } }, HttpStatusCode.BadRequest);
		await ExpectBatchAsync(admin, new { changes = new[] { new { eventKey = LeaveApproved, enabled = true, emailEnabled = false, sms = true } } }, HttpStatusCode.BadRequest);
		await ExpectBatchAsync(admin, new { changes = new[] { changes[0] with { EmailEnabled = true } } }, HttpStatusCode.BadRequest);
		await ExpectBatchAsync(admin, new { changes = new[] { changes[0] with { EventKey = PayslipIssued, Enabled = true, EmailEnabled = true } } }, HttpStatusCode.BadRequest);
		await ExpectBatchAsync(admin, new { changes = new[] { changes[0], changes[1] with { ConcurrencyStamp = "stale" } } }, HttpStatusCode.Conflict);
		(await ReadAsync()).Events.ShouldBe(first.Events);

		using var response = await admin.PutAsJsonAsync(Events, new { changes }, JsonOptions);
		await using var cleanup = await Factory.UseHrNotificationsAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var saved = (await response.Content.ReadFromJsonAsync<HrNotificationSettingsDto>(JsonOptions))!;
		saved.Events.ShouldAllBe(x => !x.Enabled && !x.EmailEnabled && x.ConcurrencyStamp != null);
		(await ReadAsync()).Events.ShouldBe(saved.Events);

		var enable = saved.Events.Select(x => new HrNotificationChangeDto(x.EventKey, true, false, x.ConcurrencyStamp)).ToArray();
		var last = enable[^1];
		await SaveAsync(admin, last.EventKey, new(true, false, last.ConcurrencyStamp));
		await ExpectBatchAsync(admin, new { changes = enable }, HttpStatusCode.Conflict);
		(await ReadAsync()).Events.Where(x => x.Enabled).ShouldHaveSingleItem().EventKey.ShouldBe(last.EventKey);

		// Two editors submit overlapping, reversed lists. Only one may use these stamps.
		var pair = enable.Take(2).ToArray();
		var attempts = await Task.WhenAll(SubmitPairAsync(pair), SubmitPairAsync(pair.Reverse().ToArray()));
		attempts.ShouldBe([HttpStatusCode.OK, HttpStatusCode.Conflict], ignoreOrder: true);
		(await ReadAsync()).Events.Count(x => x.Enabled).ShouldBe(3);

		async Task<HrNotificationSettingsDto> ReadAsync() =>
			(await admin.GetFromJsonAsync<HrNotificationSettingsDto>(Events, JsonOptions))!;

		async Task<HttpStatusCode> SubmitPairAsync(HrNotificationChangeDto[] rows)
		{
			using var result = await admin.PutAsJsonAsync(Events, new { changes = rows }, JsonOptions);
			return result.StatusCode;
		}
	}

	[HrNotificationPostgresFact]
	public async Task Whole_catalogue_checks_templates_together_and_rejects_an_unavailable_revision()
	{
		await using var notices = await Factory.UseHrNotificationsAsync();
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var initial = (await admin.GetFromJsonAsync<HrNotificationSettingsDto>(Events, JsonOptions))!;
		var changes = initial.Events.Select(x => new HrNotificationChangeDto(x.EventKey, true, false, x.ConcurrencyStamp)).ToArray();
		factory.Commands.Reset();
		await ExpectBatchAsync(admin, new { changes }, HttpStatusCode.OK);
		// Includes school access and save. Checking each enabled template separately used 46 commands.
		factory.Commands.Count.ShouldBeLessThanOrEqualTo(18);
		var saved = (await admin.GetFromJsonAsync<HrNotificationSettingsDto>(Events, JsonOptions))!;
		await DatabaseAsync(async db => await db.Set<CommunicationTemplateRevision>().Where(x => x.EventKey == LeaveApproved)
			.ExecuteUpdateAsync(update => update.SetProperty(x => x.IsRetired, true)));
		var pair = saved.Events.Where(x => x.EventKey is LeaveSubmitted or LeaveApproved)
			.Select(x => new HrNotificationChangeDto(x.EventKey, x.EventKey == LeaveApproved, false, x.ConcurrencyStamp)).ToArray();
		using var rejected = await admin.PutAsJsonAsync(Events, new { changes = pair }, JsonOptions);
		rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await rejected.Content.ReadAsStringAsync());
		(await rejected.Content.ReadAsStringAsync()).ShouldContain(NotificationErrorCodes.TemplateInvalid);
		(await admin.GetFromJsonAsync<HrNotificationSettingsDto>(Events, JsonOptions))!.Events.ShouldBe(saved.Events);
	}

	private static async Task ExpectBatchAsync(HttpClient client, object body, HttpStatusCode status)
	{
		using var response = await client.PutAsJsonAsync(Events, body, JsonOptions);
		response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync());
	}

	[HrNotificationPostgresFact]
	public async Task A_removed_rule_stays_off_even_after_provisioning()
	{
		await using var notices = await Factory.UseHrNotificationsAsync();
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var before = await SettingAsync(admin, LeaveSubmitted);
		await DatabaseAsync(async db => await db.Set<NotificationRule>().Where(x => x.EventKey == LeaveSubmitted)
			.ExecuteUpdateAsync(update => update.SetProperty(x => x.IsDeleted, true)));
		try
		{
			var removed = await SettingAsync(admin, LeaveSubmitted);
			removed.Enabled.ShouldBeFalse();
			removed.IsRemoved.ShouldBeTrue();
			await ExpectBatchAsync(admin, new { changes = new[] { new HrNotificationChangeDto(LeaveSubmitted, true, false, null) } },
				HttpStatusCode.Conflict);
			await ExpectAsync(admin, LeaveSubmitted, new(true, false, before.ConcurrencyStamp), HttpStatusCode.Conflict);
			await ExpectAsync(admin, LeaveSubmitted, new(true, false, null), HttpStatusCode.Conflict);
		}
		finally
		{
			await DatabaseAsync(async db => await db.Set<NotificationRule>().IgnoreQueryFilters()
				.Where(x => x.TenantId == HrNotificationProbe.School && x.EventKey == LeaveSubmitted && x.IsDeleted)
				.ExecuteUpdateAsync(update => update.SetProperty(x => x.IsDeleted, false)));
		}
	}
}
