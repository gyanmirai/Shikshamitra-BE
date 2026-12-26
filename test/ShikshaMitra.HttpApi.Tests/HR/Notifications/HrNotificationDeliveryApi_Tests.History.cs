using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.AttendanceAndLeaves;
using Shouldly;

namespace ShikshaMitra.HR.Notifications;

public sealed partial class HrNotificationDeliveryApi_Tests
{
	private async Task VerifyRejectedEmailRetryAsync(HttpClient admin, HttpClient staff, Staff member, DateOnly day)
	{
		const string url = "/api/hr/notifications/deliveries";
		var config = Factory.Services.GetRequiredService<IConfiguration>();
		const string workers = "BackgroundWorkers:IsEnabled", queue = "Notifications:QueueWorker:Enabled";
		var previousWorkers = config[workers];
		var previousQueue = config[queue];
		try
		{
			config[workers] = config[queue] = "true";
			factory.Mailbox.RecipientRejections[member.Email] = "450 Temporary mailbox rejection";
			var leave = await SubmitAsync(staff, day);
			await PatchAsync(admin, leave, "approve");
			await Factory.DeliverHrNotificationsAsync();
			var pending = (await admin.GetFromJsonAsync<HrDeliveryPage>(url + "?status=pending&channel=email", JsonOptions))!;
			var delivery = pending.Items.ShouldHaveSingleItem(await Factory.DescribeHrDeliveryAsync());
			delivery.RetryToken.ShouldBeNull();
			for (var i = 1; i < NotificationDispatch.MaximumAutomaticAttempts; i++)
				await RunDueAsync(delivery.Id);
			var failures = (await admin.GetFromJsonAsync<HrDeliveryPage>(url + "?status=failed&channel=email", JsonOptions))!;
			var failed = failures.Items.Single(x => x.Id == delivery.Id);
			failed.RetryToken.ShouldNotBeNullOrEmpty();
			var retry = new HrDeliveryRetry("dispatch", failed.RetryToken!);
			using var queued = await admin.PostAsJsonAsync($"{url}/{delivery.Id}/retry", retry, JsonOptions);
			queued.StatusCode.ShouldBe(HttpStatusCode.NoContent, await queued.Content.ReadAsStringAsync());
			using var replay = await admin.PostAsJsonAsync($"{url}/{delivery.Id}/retry", retry, JsonOptions);
			replay.IsSuccessStatusCode.ShouldBeFalse();
			factory.Mailbox.RecipientRejections.TryRemove(member.Email, out _);
			await Factory.DeliverHrNotificationsAsync();
			factory.Mailbox.Accepted.Count.ShouldBe(1);
			await RunDueAsync(delivery.Id);
			factory.Mailbox.Accepted.Count.ShouldBe(2, await Factory.DescribeHrDeliveryAsync());
			factory.Mailbox.Accepted.Last().Recipient.ShouldBe(member.Email);
		}
		finally
		{
			factory.Mailbox.RecipientRejections.TryRemove(member.Email, out _);
			config[workers] = previousWorkers;
			config[queue] = previousQueue;
		}

		async Task RunDueAsync(Guid id)
		{
			// Advance only the test dispatch, preserving the worker's normal claim and policy checks.
			await DatabaseAsync(async db => await db.Set<NotificationDispatch>().Where(x => x.Id == id &&
				x.Status == NotificationDispatchState.Pending && x.Channel == CommunicationChannelType.Email)
				.ExecuteUpdateAsync(set => set.SetProperty(x => x.NextAttemptAt, DateTimeOffset.UtcNow.AddSeconds(-1))));
			await Factory.DeliverHrNotificationsAsync();
		}
	}

	[HrNotificationPostgresFact]
	public async Task History_combines_only_school_deliveries_and_retries_a_rejection_once()
	{
		const string url = "/api/hr/notifications/deliveries";
		await using var notices = await Factory.UseHrNotificationsAsync();
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		using var foreign = await Factory.CreateOtherSchoolAdminAsync();
		var employee = await CreateStaffAsync(admin, "History");
		using var staff = StaffClient(employee);
		using (var denied = await staff.GetAsync(url)) denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using (var invalid = await admin.GetAsync(url + "?status=typo")) invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var day = await FutureMondayAsync();
		var now = DateTime.UtcNow;
		var failed = Mail(day, false);
		var uncertain = Mail(day.AddDays(1), null);
		var config = Factory.Services.GetRequiredService<IConfiguration>();
		const string switchKey = "BackgroundWorkers:IsEnabled";
		var previous = config[switchKey];
		try
		{
			config[switchKey] = "true";
			await DatabaseAsync(db => db.AddRangeAsync(failed, uncertain));
			await SubmitAsync(staff, day);
			var page = (await admin.GetFromJsonAsync<HrDeliveryPage>(url, JsonOptions))!;
			page.Health.Pending.ShouldBeGreaterThan(0);
			page.Items.ShouldContain(x => x.Source == "event" && x.EventKey == "HR.Leave.Submitted");
			page.Items.ShouldNotContain(x => x.Source != "attendance" && x.Recipient != null);
			var attention = (await admin.GetFromJsonAsync<HrDeliveryPage>(
				url + "?status=attention&source=attendance&channel=email", JsonOptions))!;
			attention.Health.ShouldBe(page.Health);
			attention.TotalCount.ShouldBe(2);
			var rejected = attention.Items.Single(x => x.Id == failed.Id);
			rejected.RetryToken.ShouldNotBeNullOrEmpty();
			attention.Items.Single(x => x.Id == uncertain.Id).RetryToken.ShouldBeNull();
			var token = new HrDeliveryRetry("attendance", rejected.RetryToken!);
			(await foreign.GetStringAsync(url)).ShouldNotContain(failed.Id.ToString());
			using (var denied = await foreign.PostAsJsonAsync($"{url}/{failed.Id}/retry", token, JsonOptions))
				denied.IsSuccessStatusCode.ShouldBeFalse();
			using (var blocked = await admin.PostAsJsonAsync($"{url}/{uncertain.Id}/retry",
				new HrDeliveryRetry("attendance", uncertain.ConcurrencyStamp), JsonOptions))
				blocked.IsSuccessStatusCode.ShouldBeFalse();

			foreach (var invalid in new[] { null, " ", new string('x', 65) })
			{
				using var malformed = await admin.PostAsJsonAsync($"{url}/{failed.Id}/retry",
					new { source = "attendance", retryToken = invalid }, JsonOptions);
				malformed.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await malformed.Content.ReadAsStringAsync());
			}

			using var queued = await admin.PostAsJsonAsync($"{url}/{failed.Id}/retry", token, JsonOptions);
			queued.StatusCode.ShouldBe(HttpStatusCode.NoContent);
			using var replay = await admin.PostAsJsonAsync($"{url}/{failed.Id}/retry", token, JsonOptions);
			replay.IsSuccessStatusCode.ShouldBeFalse();
			await Factory.DeliverHrNotificationsAsync();
			var inbox = (await admin.GetFromJsonAsync<HrDeliveryPage>(url + "?source=events&channel=inApp", JsonOptions))!;
			inbox.Items.ShouldContain(x => x.Source == "dispatch" && x.EventKey == "HR.Leave.Submitted");
			inbox.Health.Uncertain.ShouldBe(1);
			inbox.Health.Failed.ShouldBe(0);
		}
		finally
		{
			config[switchKey] = previous;
			await DatabaseAsync(async db =>
			{
				foreach (var id in new[] { failed.Id, uncertain.Id })
					if (await db.FindAsync<NotificationInfo>(id) is { } row) db.Remove(row);
			});
		}

		NotificationInfo Mail(DateOnly date, bool? accepted)
		{
			var mail = NotificationInfo.Queue(HrNotificationProbe.School, employee.Employee, Guid.NewGuid(), date,
				EmployeeAttendanceStatusType.Present, employee.Name, now);
			mail.TryClaim(now, true).ShouldBeTrue();
			mail.RecordOutcome(1, now, accepted, false);
			return mail;
		}
	}
}
