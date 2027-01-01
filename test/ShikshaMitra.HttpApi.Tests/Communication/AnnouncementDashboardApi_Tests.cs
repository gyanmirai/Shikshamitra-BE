using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Communication)]
public class AnnouncementDashboardApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private string Url => $"/api/announcements/dashboard?academicYearId={Factory.SeededAcademicYearId}";

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Report_counts_published_timestamps_and_distinct_notice_account_receipts()
	{
		var before = await GetAndReadAsync<AnnouncementDashboardDto>(Url);
		var zone = TimeZoneInfo.FindSystemTimeZoneById(before.TimeZone);
		DateTimeOffset Boundary(DateOnly date) => new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone));
		var now = DateTimeOffset.UtcNow;
		var firstId = Guid.NewGuid();
		var secondId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var accountId = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var campaigns = services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>();
			Task SaveAsync(Guid id, DateTimeOffset? publishedAt, CommunicationCampaignStatus status, Guid? year,
				DateTimeOffset? scheduledAt = null) =>
				campaigns.InsertAsync(new CommunicationCampaign(id, tenantId)
				{
					AcademicYearId = year, CampaignType = "Announcement", Title = "Dashboard synthetic notice",
					PublishedAt = publishedAt, Status = status,
					ScheduledAt = scheduledAt,
					DueAt = now.AddDays(2)
				});
			await SaveAsync(firstId, Boundary(before.FromDate.AddDays(2)), CommunicationCampaignStatus.Sent, Factory.SeededAcademicYearId);
			await SaveAsync(secondId, Boundary(before.ToDate), CommunicationCampaignStatus.Sent, Factory.SeededAcademicYearId);
			await SaveAsync(Guid.NewGuid(), Boundary(before.FromDate).AddSeconds(-1), CommunicationCampaignStatus.Sent, Factory.SeededAcademicYearId);
			await SaveAsync(Guid.NewGuid(), Boundary(before.ToDate), CommunicationCampaignStatus.Cancelled, Factory.SeededAcademicYearId);
			await SaveAsync(Guid.NewGuid(), Boundary(before.ToDate), CommunicationCampaignStatus.Sent, null);
			await SaveAsync(Guid.NewGuid(), null, CommunicationCampaignStatus.Draft, Factory.SeededAcademicYearId);
			await SaveAsync(Guid.NewGuid(), null, CommunicationCampaignStatus.Scheduled, Factory.SeededAcademicYearId,
				before.GeneratedAt.AddDays(-1));
			await SaveAsync(Guid.NewGuid(), null, CommunicationCampaignStatus.Scheduled, Factory.SeededAcademicYearId,
				Boundary(before.ToDate.AddDays(1)).AddSeconds(-1));
			var inbox = services.GetRequiredService<IRepository<NotificationInboxItem, Guid>>();
			var read = NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), tenantId, accountId, firstId, "Notice", "Body", null, "student");
			read.MarkRead(now);
			var duplicate = NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), tenantId, accountId, firstId, "Notice", "Body", null, "guardian");
			duplicate.Acknowledge(now);
			var unread = NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), tenantId, accountId, secondId, "Notice", "Body", null, "student");
			await inbox.InsertAsync(read);
			await inbox.InsertAsync(duplicate);
			await inbox.InsertAsync(unread);
			await unit.CompleteAsync();
		}

		var after = await GetAndReadAsync<AnnouncementDashboardDto>(Url);
		after.FromDate.ShouldBe(before.FromDate);
		after.ToDate.ShouldBe(before.ToDate);
		after.PublishedDaily.Select((day, index) => day.Count - before.PublishedDaily[index].Count)
			.ShouldBe(new[] { 0, 0, 1, 0, 0, 0, 1 });
		(after.PublishedToday - before.PublishedToday).ShouldBe(1);
		(after.DraftCount - before.DraftCount).ShouldBe(1);
		(after.ScheduledToday - before.ScheduledToday).ShouldBe(1);
		after.Recent.Count.ShouldBeLessThanOrEqualTo(5);
		(after.Receipts!.InAppSentCount - before.Receipts!.InAppSentCount).ShouldBe(2);
		(after.Receipts.ReadCount - before.Receipts.ReadCount).ShouldBe(1);
		(after.Receipts.AcknowledgedCount - before.Receipts.AcknowledgedCount).ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Selected_period_filters_activity_and_receipts_but_keeps_current_work_operational_counts()
	{
		var current = await GetAndReadAsync<AnnouncementDashboardDto>(Url);
		var from = current.ToDate.AddDays(-20);
		var to = from.AddDays(9);
		var selection = $"{Url}&fromDate={from:yyyy-MM-dd}&toDate={to:yyyy-MM-dd}";
		var before = await GetAndReadAsync<AnnouncementDashboardDto>(selection);
		before.FromDate.ShouldBe(from);
		before.ToDate.ShouldBe(to);
		before.PublishedDaily.Select(day => day.Date).ShouldBe(Enumerable.Range(0, 10).Select(from.AddDays));
		var zone = TimeZoneInfo.FindSystemTimeZoneById(before.TimeZone);
		DateTimeOffset Boundary(DateOnly date) => new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone));
		var now = DateTimeOffset.UtcNow;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var todayId = Guid.NewGuid();
		var selectedLastId = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var campaigns = services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>();
			var inbox = services.GetRequiredService<IRepository<NotificationInboxItem, Guid>>();
			async Task AddPublishedAsync(Guid id, DateTimeOffset timestamp)
			{
				await campaigns.InsertAsync(new CommunicationCampaign(id, tenantId)
				{
					AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = "Selected period notice",
					PublishedAt = timestamp, Status = CommunicationCampaignStatus.Sent, DueAt = now.AddDays(2)
				});
				var receipt = NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), tenantId, Guid.NewGuid(), id, "Notice", "Body", null, null);
				receipt.Acknowledge(now);
				await inbox.InsertAsync(receipt);
			}
			await AddPublishedAsync(Guid.NewGuid(), Boundary(from).AddSeconds(-1));
			await AddPublishedAsync(Guid.NewGuid(), Boundary(from));
			await AddPublishedAsync(Guid.NewGuid(), Boundary(from.AddDays(7)).AddSeconds(-1));
			await AddPublishedAsync(Guid.NewGuid(), Boundary(from.AddDays(7)));
			await AddPublishedAsync(selectedLastId, Boundary(to.AddDays(1)).AddSeconds(-1));
			await AddPublishedAsync(Guid.NewGuid(), Boundary(to.AddDays(1)));
			await AddPublishedAsync(todayId, Boundary(current.ToDate));
			await campaigns.InsertAsync(new CommunicationCampaign(Guid.NewGuid(), tenantId)
			{
				AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = "Current draft",
				Status = CommunicationCampaignStatus.Draft
			});
			await campaigns.InsertAsync(new CommunicationCampaign(Guid.NewGuid(), tenantId)
			{
				AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = "Scheduled today",
				Status = CommunicationCampaignStatus.Scheduled, ScheduledAt = Boundary(current.ToDate.AddDays(1)).AddSeconds(-1)
			});
			await unit.CompleteAsync();
		}

		var after = await GetAndReadAsync<AnnouncementDashboardDto>(selection);
		after.PublishedDaily.Select((day, index) => day.Count - before.PublishedDaily[index].Count)
			.ShouldBe(new[] { 1, 0, 0, 0, 0, 0, 1, 1, 0, 1 });
		(after.PublishedToday - before.PublishedToday).ShouldBe(1);
		(after.ScheduledToday - before.ScheduledToday).ShouldBe(1);
		(after.DraftCount - before.DraftCount).ShouldBe(1);
		(after.Receipts!.InAppSentCount - before.Receipts!.InAppSentCount).ShouldBe(4);
		(after.Receipts.AcknowledgedCount - before.Receipts.AcknowledgedCount).ShouldBe(4);
		after.Recent.ShouldNotContain(item => item.Id == todayId);
		after.Recent.ShouldContain(item => item.Id == selectedLastId);
		var selectedStart = Boundary(from);
		var selectedEnd = Boundary(to.AddDays(1));
		after.Recent.ShouldAllBe(item => item.PublishedAt >= selectedStart && item.PublishedAt < selectedEnd);
	}

	[Theory]
	[InlineData("Communication.Dashboard.View")]
	[InlineData("Communication.Announcements.View")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Both_dashboard_and_announcement_view_permissions_are_required(string permission)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, Url);
		request.Headers.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		request.Headers.Add(TestAuthHandler.TestRolesHeader, "unassigned");
		request.Headers.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, permission);
		using var response = await Client.SendAsync(request);
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Unknown_academic_year_is_forbidden()
	{
		using var response = await Client.GetAsync($"/api/announcements/dashboard?academicYearId={Guid.NewGuid()}");
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Shared_announcements_are_visible_but_their_receipts_are_excluded_from_restricted_totals()
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(
				new IdentityUser(userId, userId.ToString("N"), userId.ToString("N") + "@example.test", tenantId), autoSave: true);
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: userId, academicYearId: Factory.SeededAcademicYearId,
					educationBoardId: Factory.SeededBoardId, educationMediumId: Factory.SeededMediumId), autoSave: true);
			await unit.CompleteAsync();
		}

		using var client = CreateClientAs(userId);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			"Communication.Dashboard.View,Communication.Announcements.View");
		var before = (await client.GetFromJsonAsync<AnnouncementDashboardDto>(Url, JsonOptions))!;
		var fullId = Guid.NewGuid();
		var sharedId = Guid.NewGuid();
		var now = DateTimeOffset.UtcNow;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var campaigns = services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>();
			var inbox = services.GetRequiredService<IRepository<NotificationInboxItem, Guid>>();
			foreach (var (id, schoolWide) in new[] { (fullId, false), (sharedId, true) })
			{
				await campaigns.InsertAsync(new CommunicationCampaign(id, tenantId)
				{
					AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = "Scoped dashboard notice",
					Status = CommunicationCampaignStatus.Sent, PublishedAt = now, DueAt = now.AddDays(1),
					AudienceDefinitionJson = JsonSerializer.Serialize(new CommunicationAudienceDefinitionDto
					{
						AutoGroup = new AnnouncementAutoAudienceDto
						{
							Roles = ["Students"], BoardIds = schoolWide ? [] : [Factory.SeededBoardId],
							MediumIds = schoolWide ? [] : [Factory.SeededMediumId]
						}
					}, JsonOptions)
				});
				var receipt = NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), tenantId, Guid.NewGuid(), id, "Notice", "Body", null, null);
				receipt.Acknowledge(now);
				await inbox.InsertAsync(receipt);
			}
			await unit.CompleteAsync();
		}

		var after = (await client.GetFromJsonAsync<AnnouncementDashboardDto>(Url, JsonOptions))!;
		(after.PublishedToday - before.PublishedToday).ShouldBe(2);
		after.Recent.ShouldContain(item => item.Id == fullId);
		after.Recent.ShouldContain(item => item.Id == sharedId);
		(after.Receipts!.InAppSentCount - (before.Receipts?.InAppSentCount ?? 0)).ShouldBe(1);
		(after.Receipts.ReadCount - (before.Receipts?.ReadCount ?? 0)).ShouldBe(1);
		(after.Receipts.AcknowledgedCount - (before.Receipts?.AcknowledgedCount ?? 0)).ShouldBe(1);
	}
}
