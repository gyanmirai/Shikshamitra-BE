using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
public class CommunicationDeliveryPerformanceApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string PerformanceUrl = "/api/communication/dashboard/delivery-performance";
	private const string HistoryUrl = "/api/communication/delivery-attempts";

	[Fact]
	public async Task Complete_week_reconciles_daily_channel_and_history_counts()
	{
		var year = Factory.SeededAcademicYearId;
		var before = await ReadPerformanceAsync(year);
		before.Daily.Count.ShouldBe(7);
		before.ToDate.ShouldBe(before.FromDate.AddDays(6));
		var zone = TimeZoneInfo.FindSystemTimeZoneById(before.TimeZone);
		var start = TimeZoneInfo.ConvertTimeToUtc(before.FromDate.ToDateTime(TimeOnly.MinValue), zone);
		var campaignId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			CommunicationCampaign Campaign(Guid id, string type, Guid? academicYearId) => new(id, tenantId)
			{
				CampaignType = type, AcademicYearId = academicYearId, Title = "Delivery performance", Body = "Test"
			};
			db.Add(Campaign(campaignId, "Notification", year));
			var protectedId = Guid.NewGuid();
			db.Add(Campaign(protectedId, "AcademicNotification", year));
			var outsideYearId = Guid.NewGuid();
			db.Add(Campaign(outsideYearId, "Notification", null));
			void Attempt(Guid owner, CommunicationChannelType channel, CommunicationDeliveryStatus status, DateTime createdAt, bool deleted = false)
			{
				db.Add(new DeliveryAttempt(Guid.NewGuid(), tenantId)
				{
					CampaignId = owner, Channel = channel, Status = status,
					CreationTime = createdAt, Destination = "sample", IsDeleted = deleted
				});
			}
			for (var i = 0; i < 4; i++)
				Attempt(campaignId, CommunicationChannelType.InApp, CommunicationDeliveryStatus.Delivered, start);
			for (var i = 0; i < 3; i++)
				Attempt(campaignId, CommunicationChannelType.Sms, CommunicationDeliveryStatus.Read, start.AddDays(1));
			for (var i = 0; i < 2; i++)
				Attempt(campaignId, CommunicationChannelType.Email, CommunicationDeliveryStatus.Failed, start.AddDays(2));
			Attempt(campaignId, CommunicationChannelType.WhatsApp, CommunicationDeliveryStatus.Bounced, start.AddDays(3));
			Attempt(campaignId, CommunicationChannelType.InApp, CommunicationDeliveryStatus.Skipped, start.AddDays(4));
			Attempt(campaignId, CommunicationChannelType.Email, CommunicationDeliveryStatus.Sent, start.AddDays(5));
			Attempt(campaignId, CommunicationChannelType.WebPush, CommunicationDeliveryStatus.UnknownAcceptance, start.AddDays(6));
			Attempt(campaignId, CommunicationChannelType.InApp, CommunicationDeliveryStatus.Acknowledged, start.AddDays(6));
			Attempt(campaignId, CommunicationChannelType.InApp, CommunicationDeliveryStatus.Replied, start.AddDays(6));
			Attempt(campaignId, CommunicationChannelType.InApp, CommunicationDeliveryStatus.Delivered, start.AddSeconds(-1));
			Attempt(campaignId, CommunicationChannelType.InApp, CommunicationDeliveryStatus.Delivered, start.AddDays(7));
			Attempt(campaignId, CommunicationChannelType.InApp, CommunicationDeliveryStatus.Delivered, start, deleted: true);
			Attempt(protectedId, CommunicationChannelType.InApp, CommunicationDeliveryStatus.Delivered, start);
			Attempt(outsideYearId, CommunicationChannelType.InApp, CommunicationDeliveryStatus.Delivered, start);
			await db.SaveChangesAsync();
			await uow.CompleteAsync();
		}

		var after = await ReadPerformanceAsync(year);
		(after.Totals.Attempts - before.Totals.Attempts).ShouldBe(15);
		(after.Totals.Confirmed - before.Totals.Confirmed).ShouldBe(9);
		(after.Totals.Exceptions - before.Totals.Exceptions).ShouldBe(4);
		(after.Totals.Unconfirmed - before.Totals.Unconfirmed).ShouldBe(2);
		after.Daily.Select((day, index) => day.Attempts - before.Daily[index].Attempts)
			.ShouldBe(new[] { 4, 3, 2, 1, 1, 1, 3 });
		after.Channels.Sum(channel => channel.Attempts).ShouldBe(after.Totals.Attempts);
		after.Channels.Sum(channel => channel.Confirmed).ShouldBe(after.Totals.Confirmed);
		after.Daily.Sum(day => day.Exceptions).ShouldBe(after.Totals.Exceptions);
		after.Daily.Sum(day => day.Unconfirmed).ShouldBe(after.Totals.Unconfirmed);
		after.Channels.ShouldContain(channel => channel.Channel == CommunicationChannelType.WebPush);

		foreach (var (outcome, expected) in new[]
		{
			(CommunicationDeliveryOutcome.Confirmed, 9),
			(CommunicationDeliveryOutcome.Exception, 4),
			(CommunicationDeliveryOutcome.Unconfirmed, 2)
		})
		{
			var url = $"{HistoryUrl}?academicYearId={year}&campaignId={campaignId}&fromDate={after.FromDate:yyyy-MM-dd}&toDate={after.ToDate:yyyy-MM-dd}&outcome={(int)outcome}&maxResultCount=1";
			var history = await GetAndReadAsync<Volo.Abp.Application.Dtos.PagedResultDto<DeliveryAttemptDto>>(url);
			history.TotalCount.ShouldBe(expected);
			history.Items.Count.ShouldBe(1);
		}
		var searchUrl = $"{HistoryUrl}?academicYearId={year}&campaignId={campaignId}&fromDate={after.FromDate:yyyy-MM-dd}&toDate={after.ToDate:yyyy-MM-dd}&maxResultCount=1";
		(await GetAndReadAsync<Volo.Abp.Application.Dtos.PagedResultDto<DeliveryAttemptDto>>(searchUrl + "&search=sample")).TotalCount.ShouldBe(15);
		(await GetAndReadAsync<Volo.Abp.Application.Dtos.PagedResultDto<DeliveryAttemptDto>>(searchUrl + "&search=no-match")).TotalCount.ShouldBe(0);
	}

	[Fact]
	public async Task Selected_period_spanning_multiple_windows_reconciles_school_day_and_channel_counts()
	{
		var year = Factory.SeededAcademicYearId;
		var current = await ReadPerformanceAsync(year);
		var from = current.ToDate.AddDays(-20);
		var to = from.AddDays(9);
		var selection = $"{PerformanceUrl}?academicYearId={year}&fromDate={from:yyyy-MM-dd}&toDate={to:yyyy-MM-dd}";
		var before = await GetAndReadAsync<CommunicationDeliveryPerformanceDto>(selection);
		before.FromDate.ShouldBe(from);
		before.ToDate.ShouldBe(to);
		before.Daily.Select(day => day.Date).ShouldBe(Enumerable.Range(0, 10).Select(from.AddDays));
		var zone = TimeZoneInfo.FindSystemTimeZoneById(before.TimeZone);
		DateTime Boundary(DateOnly date) => TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone);
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var campaign = new CommunicationCampaign(Guid.NewGuid(), tenantId)
			{
				CampaignType = "Notification", AcademicYearId = year, Title = "Multi-window dashboard delivery", Body = "Test"
			};
			db.Add(campaign);
			foreach (var (time, channel, status) in new[]
			{
				(Boundary(from).AddSeconds(-1), CommunicationChannelType.InApp, CommunicationDeliveryStatus.Delivered),
				(Boundary(from), CommunicationChannelType.InApp, CommunicationDeliveryStatus.Delivered),
				(Boundary(from.AddDays(7)).AddSeconds(-1), CommunicationChannelType.Email, CommunicationDeliveryStatus.Failed),
				(Boundary(from.AddDays(7)), CommunicationChannelType.InApp, CommunicationDeliveryStatus.Sent),
				(Boundary(to.AddDays(1)).AddSeconds(-1), CommunicationChannelType.WebPush, CommunicationDeliveryStatus.Read),
				(Boundary(to.AddDays(1)), CommunicationChannelType.InApp, CommunicationDeliveryStatus.Delivered)
			})
				db.Add(new DeliveryAttempt(Guid.NewGuid(), tenantId)
				{
					CampaignId = campaign.Id, Channel = channel, Status = status, CreationTime = time, Destination = "sample"
				});
			await db.SaveChangesAsync();
			await uow.CompleteAsync();
		}

		var after = await GetAndReadAsync<CommunicationDeliveryPerformanceDto>(selection);
		(after.Totals.Attempts - before.Totals.Attempts).ShouldBe(4);
		(after.Totals.Confirmed - before.Totals.Confirmed).ShouldBe(2);
		(after.Totals.Exceptions - before.Totals.Exceptions).ShouldBe(1);
		(after.Totals.Unconfirmed - before.Totals.Unconfirmed).ShouldBe(1);
		after.Daily.Select((day, index) => day.Attempts - before.Daily[index].Attempts)
			.ShouldBe(new[] { 1, 0, 0, 0, 0, 0, 1, 1, 0, 1 });
		after.Channels.Sum(channel => channel.Attempts).ShouldBe(after.Totals.Attempts);
		after.Daily.Sum(day => day.Confirmed).ShouldBe(after.Totals.Confirmed);
		(after.Channels.Single(channel => channel.Channel == CommunicationChannelType.InApp).Attempts -
			before.Channels.Single(channel => channel.Channel == CommunicationChannelType.InApp).Attempts).ShouldBe(2);
		var oneDay = await GetAndReadAsync<CommunicationDeliveryPerformanceDto>($"{PerformanceUrl}?academicYearId={year}&fromDate={to:yyyy-MM-dd}&toDate={to:yyyy-MM-dd}");
		oneDay.Daily.Count.ShouldBe(1);
		oneDay.Totals.Attempts.ShouldBe(after.Daily[^1].Attempts);
	}

	[Theory]
	[InlineData("&fromDate=2026-12-01")]
	[InlineData("&toDate=2026-12-01")]
	[InlineData("&fromDate=2026-12-02&toDate=2026-12-01")]
	[InlineData("&fromDate=2026-01-01&toDate=2026-04-04")]
	[InlineData("&fromDate=0001-01-01&toDate=0001-01-01")]
	[InlineData("&fromDate=9999-12-31&toDate=9999-12-31")]
	public async Task Both_dashboard_endpoints_reject_invalid_selected_periods(string range)
	{
		var yearQuery = $"?academicYearId={Factory.SeededAcademicYearId}{range}";
		using var delivery = await Client.GetAsync(PerformanceUrl + yearQuery);
		using var announcements = await Client.GetAsync("/api/announcements/dashboard" + yearQuery);
		delivery.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		announcements.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	public async Task Both_dashboard_endpoints_accept_a_93_day_inclusive_period()
	{
		const string range = "&fromDate=2026-01-01&toDate=2026-04-03";
		var query = $"?academicYearId={Factory.SeededAcademicYearId}{range}";
		var delivery = await GetAndReadAsync<CommunicationDeliveryPerformanceDto>(PerformanceUrl + query);
		var announcements = await GetAndReadAsync<AnnouncementDashboardDto>("/api/announcements/dashboard" + query);
		delivery.Daily.Count.ShouldBe(93);
		announcements.PublishedDaily.Count.ShouldBe(93);
		delivery.FromDate.ShouldBe(new DateOnly(2026, 1, 1));
		announcements.ToDate.ShouldBe(new DateOnly(2026, 4, 3));
	}

	[Fact]
	public async Task Invalid_academic_year_is_forbidden()
	{
		using var response = await Client.GetAsync($"{PerformanceUrl}?academicYearId={Guid.NewGuid()}");
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task Dashboard_view_permission_is_required()
	{
		using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get,
			$"{PerformanceUrl}?academicYearId={Factory.SeededAcademicYearId}");
		request.Headers.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		request.Headers.Add(TestAuthHandler.TestRolesHeader, "unassigned");
		request.Headers.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "Communication.History.View");
		using var response = await Client.SendAsync(request);
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task Board_only_scope_cannot_read_whole_year_delivery_counts()
	{
		var userId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(
				new IdentityUser(userId, userId.ToString("N"), userId.ToString("N") + "@example.test", tenantId), autoSave: true);
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: userId,
					academicYearId: Factory.SeededAcademicYearId, educationBoardId: Factory.SeededBoardId), autoSave: true);
			await uow.CompleteAsync();
		}
		using var restricted = CreateClientAs(userId);
		restricted.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
		restricted.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "Communication.Dashboard.View");
		using var response = await restricted.GetAsync($"{PerformanceUrl}?academicYearId={Factory.SeededAcademicYearId}");
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var ranged = await restricted.GetAsync($"{PerformanceUrl}?academicYearId={Factory.SeededAcademicYearId}&fromDate=2026-01-01&toDate=2026-01-10");
		ranged.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	private async Task<CommunicationDeliveryPerformanceDto> ReadPerformanceAsync(Guid year)
	{
		using var response = await Client.GetAsync($"{PerformanceUrl}?academicYearId={year}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<CommunicationDeliveryPerformanceDto>(JsonOptions))!;
	}
}
