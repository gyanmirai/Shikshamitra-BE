using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Communication;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Identity;
using HrPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.HR.Notifications;

public sealed partial class HrNotificationDeliveryApi_Tests
{
	[HrNotificationPostgresFact]
	public async Task Test_email_uses_only_the_verified_operator_and_never_repeats_a_claim()
	{
		const string url = "/api/hr/notifications/test-email";
		const string enabled = "Notifications:QueueWorker:Enabled";
		var actor = await Factory.SeedVerifiedLeaveAdminAsync();
		using var admin = CreateClientAs(actor);
		var viewer = await CreateStaffAsync(admin, "Viewer");
		using var viewerClient = StaffClient(viewer);
		await GrantAsync(HrPermissions.Notification.View, viewer.User);
		await DatabaseAsync(async db => await db.AddAsync(new UserScopeAssignment(Guid.NewGuid(), HrNotificationProbe.School, userId: viewer.User)));
		await Factory.InSchoolAsync(services => services.GetRequiredService<IUserScopeService>().InvalidateUserScopeCacheAsync(viewer.User));
		var requestId = Guid.NewGuid();
		using (var forbidden = await viewerClient.PostAsJsonAsync(url, new { requestId }, JsonOptions))
			forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using (var invalid = await admin.PostAsJsonAsync(url, new { requestId, recipient = "other@example.invalid" }, JsonOptions))
			invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		foreach (var body in new object[] { new { }, new { requestId = Guid.Empty } })
		{
			using var missing = await admin.PostAsJsonAsync(url, body, JsonOptions);
			missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await missing.Content.ReadAsStringAsync());
		}

		var config = Factory.Services.GetRequiredService<IConfiguration>();
		var originalSwitch = config[enabled];
		var testProvider = Guid.NewGuid();
		var optOut = Guid.NewGuid();
		var previousMail = factory.Mailbox.Accepted.ToArray();
		try
		{
			config[enabled] = "false";
			(await SendAsync(requestId)).ShouldBe("paused");
			config[enabled] = "true";
			await DatabaseAsync(async db =>
			{
				if (!await db.Set<ChannelProviderSetting>().AnyAsync(x => x.Channel == CommunicationChannelType.Email && x.IsEnabled))
					await db.AddAsync(new ChannelProviderSetting(testProvider, HrNotificationProbe.School) {
						Channel = CommunicationChannelType.Email, ProviderName = "SMTP", IsEnabled = true, IsDefault = true,
						ConsentRequired = false, Status = CommunicationProviderStatus.Enabled
					});
				(await db.Set<IdentityUser>().SingleAsync(x => x.Id == actor)).SetEmailConfirmed(false);
			});
			(await SendAsync(requestId)).ShouldBe("emailUnverified");
			await DatabaseAsync(async db =>
			{
				var user = await db.Set<IdentityUser>().SingleAsync(x => x.Id == actor);
				user.SetEmailConfirmed(true);
				await db.AddAsync(new ConsentRecord(optOut, HrNotificationProbe.School) {
					RecipientType = "User", RecipientId = actor, Channel = CommunicationChannelType.Email,
					Destination = user.Email!, Status = CommunicationConsentStatus.OptedOut
				});
			});
			(await SendAsync(requestId)).ShouldBe("ineligible");
			await DatabaseAsync(async db => await db.Set<ConsentRecord>().Where(x => x.Id == optOut).ExecuteDeleteAsync());

			var raced = await Task.WhenAll(SendAsync(requestId), SendAsync(requestId));
			raced.ShouldContain("accepted");
			raced.ShouldAllBe(x => x == "accepted" || x == "uncertain");
			(await SendAsync(requestId)).ShouldBe("accepted");
			(await SendAsync(Guid.NewGuid())).ShouldBe("rateLimited");
			// Simulate losing the provider response, then replay the same operation.
			await DatabaseAsync(async db => await db.Set<CommunicationCampaign>()
				.Where(x => x.SourceEntityType == "HR.TestEmail" && x.SourceEntityId == actor)
				.ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, CommunicationCampaignStatus.Sending)));
			(await SendAsync(requestId)).ShouldBe("uncertain");
			var sent = factory.Mailbox.Accepted.Skip(previousMail.Length).ShouldHaveSingleItem();
			sent.Recipient.ShouldBe($"hr-admin-{actor:N}@example.test");
			sent.Message.Subject.ShouldBe("[Test] HR notifications");
		}
		finally
		{
			config[enabled] = originalSwitch;
			factory.Mailbox.Accepted.Clear();
			foreach (var item in previousMail) factory.Mailbox.Accepted.Enqueue(item);
			await DatabaseAsync(async db =>
			{
				await db.Set<ConsentRecord>().Where(x => x.Id == optOut).ExecuteDeleteAsync();
				await db.Set<ChannelProviderSetting>().Where(x => x.Id == testProvider).ExecuteDeleteAsync();
				await db.Set<CommunicationCampaign>().Where(x => x.SourceEntityType == "HR.TestEmail" && x.SourceEntityId == actor)
					.ExecuteDeleteAsync();
			});
		}

		async Task<string> SendAsync(Guid id) =>
			(await PostAsync<HrTestEmailResult>(admin, url, new HrTestEmailInput(id))).Status;
	}
}
