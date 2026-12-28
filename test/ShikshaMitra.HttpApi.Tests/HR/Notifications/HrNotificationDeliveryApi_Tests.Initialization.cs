using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves;
using Shouldly;
using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;

namespace ShikshaMitra.HR.Notifications;

public sealed partial class HrNotificationDeliveryApi_Tests
{
	[HrNotificationPostgresFact]
	public async Task First_leave_requests_initialize_in_app_delivery_even_before_the_worker_starts()
	{
		var adminId = await Factory.SeedVerifiedLeaveAdminAsync();
		using var admin = CreateClientAs(adminId);
		var first = await CreateStaffAsync(admin, "First");
		var second = await CreateStaffAsync(admin, "Second");
		using var firstClient = StaffClient(first);
		using var secondClient = StaffClient(second);
		var day = await FutureMondayAsync();

		var ids = await Task.WhenAll(SubmitAsync(firstClient, day), SubmitAsync(secondClient, day));
		var setting = await SettingAsync(admin, LeaveSubmitted);
		// Register cleanup only after both submissions and the settings read, since it also provisions defaults.
		await using var cleanup = await Factory.UseHrNotificationsAsync();
		foreach (var id in ids)
			(await Factory.ReadHrCapturesAsync(id)).ShouldHaveSingleItem().EventKey.ShouldBe(LeaveSubmitted);
		setting.ConcurrencyStamp.ShouldNotBeNull();
		setting.Enabled.ShouldBeTrue();
		setting.EmailEnabled.ShouldBeFalse();
		await Factory.DeliverHrNotificationsAsync();
		foreach (var id in ids)
			(await Factory.ReadHrInboxAsync(id)).Count(x => x.UserId == adminId).ShouldBe(1);
	}

	[HrNotificationPostgresFact]
	public async Task First_leave_request_rolls_back_default_setup_when_capture_fails()
	{
		using var admin = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var member = await CreateStaffAsync(admin, "Rollback");
		using var client = StaffClient(member);
		var day = await FutureMondayAsync();
		factory.Barrier.FailNextCommand("INSERT INTO \"NotificationIntents\"");
		using var failed = await SendLeaveAsync(client, day);
		failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError, await failed.Content.ReadAsStringAsync());
		factory.Barrier.InjectedCommandFailed.ShouldBeTrue();
		(await SettingAsync(admin, LeaveSubmitted)).ConcurrencyStamp.ShouldBeNull();
		await DatabaseAsync(async db =>
			(await db.Set<EmployeeLeave>().CountAsync(x => x.EmployeeId == member.Employee)).ShouldBe(0));
		(await Factory.ReadHrCapturesAsync()).ShouldBeEmpty();
	}
}
