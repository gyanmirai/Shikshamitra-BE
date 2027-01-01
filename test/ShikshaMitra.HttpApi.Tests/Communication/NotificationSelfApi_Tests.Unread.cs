using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Performance;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
public sealed class NotificationUnreadPostgres_Tests
{
	[AcademicPerformancePostgresFact]
	public async Task The_badge_matches_the_visible_inbox_after_access_and_read_changes_on_PostgreSQL()
	{
		await using var factory = new AcademicPerformancePostgresTestFactory();
		var scenario = new NotificationSelfApi_Tests(factory);
		await scenario.Unread_announcements_exclude_cancelled_campaigns_and_the_same_recipient_in_another_school();
		await scenario.Unread_total_tracks_staff_permission_and_guardian_access_independently_in_a_mixed_inbox();
		await scenario.Unread_staff_transport_checks_the_historical_enrollment_in_the_assigned_division();
		await scenario.Unread_count_checks_the_transport_request_and_current_family_link("student", "self");
		await scenario.Unread_audit_notices_require_current_year_scope_and_each_events_own_grant();
		await scenario.Pending_guardian_review_suspends_existing_child_inbox_access_until_the_review_is_resolved();
		await scenario.Unread_dispatch_count_does_not_query_the_full_application_model();
	}
}

public partial class NotificationSelfApi_Tests
{
	[Fact]
	public async Task Unread_dispatch_count_does_not_query_the_full_application_model()
	{
		var owner = await CreatePersonalUserAsync();
		var report = await SeedInboxAsync(owner);
		using var client = CreateClientAs(owner);
		await AssertUnreadAsync(client, report);
	}

	[Fact]
	public async Task Unread_total_tracks_staff_permission_and_guardian_access_independently_in_a_mixed_inbox()
	{
		var owner = await CreatePersonalUserAsync();
		var student = await SeedLinkedStudentAsync(owner, "guardian", "mother");
		await ConfirmFamilyAccountsAsync(owner);
		using var client = CreateClientAs(owner);
		var report = await SeedInboxAsync(owner);
		await AssertUnreadAsync(client, report);

		var homework = await SeedInboxAsync(owner, "Guardian", student);
		var refund = await SeedInboxAsync(owner, "Guardian", student, audit: FinanceAuditNotificationEvents.Find("Finance.Refund.Paid")!);
		var guardianMessage = await SeedTransportNoticeAsync(owner, student, "guardian");
		var staffMessage = await SeedTransportNoticeAsync(owner, student, "staff");
		await AssertUnreadAsync(client, report, homework, refund, guardianMessage, staffMessage);

		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "none");
		await AssertUnreadAsync(client, report, homework, guardianMessage);
		client.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		using var read = await client.PostAsync($"{Route}/inbox/{staffMessage}/read", null);
		read.EnsureSuccessStatusCode();
		await AssertUnreadAsync(client, report, homework, refund, guardianMessage);

		await RevokeLinkAsync(owner, student);
		await AssertUnreadAsync(client, report);
	}

	[Fact]
	public async Task Unread_staff_transport_checks_the_historical_enrollment_in_the_assigned_division()
	{
		var owner = await CreatePersonalUserAsync();
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var student = new Student(Guid.NewGuid(), school, "Historical", null, "Rider", Factory.SeededAcademicYearId,
			Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId, status: StudentLifeCycleStatusEnum.Admission);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var contexts = services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>();
		using (var unit = units.Begin(requiresNew: true))
		{
			var db = await contexts.GetDbContextAsync();
			db.AddRange(student, new UserScopeAssignment(Guid.NewGuid(), school, userId: owner,
				academicYearId: Factory.SeededAcademicYearId, educationBoardId: Factory.SeededBoardId,
				educationMediumId: Factory.SeededMediumId, educationMediumStageId: Factory.SeededMediumStageId,
				standardId: Factory.SeededStandardId, divisionId: Factory.SeededDivisionId));
			await unit.CompleteAsync();
		}

		var message = await SeedTransportNoticeAsync(owner, student.Id, "staff", grantYearScope: false);
		using var client = CreateClientAs(owner);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Staff");
		await AssertUnreadAsync(client);

		using (var unit = units.Begin(requiresNew: true))
		{
			var db = await contexts.GetDbContextAsync();
			var enrollment = StudentEnrollment.Create(Guid.NewGuid(), school, student.Id, Factory.SeededAcademicYearId,
				Factory.SeededStandardId, Factory.SeededDivisionId);
			enrollment.Deactivate();
			db.Add(enrollment);
			await unit.CompleteAsync();
		}
		await AssertUnreadAsync(client, message);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "none");
		await AssertUnreadAsync(client);
	}

	[Fact]
	public async Task Unread_audit_notices_require_current_year_scope_and_each_events_own_grant()
	{
		var owner = await CreatePersonalUserAsync();
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var first = FinanceAuditNotificationEvents.Find("Finance.ConcessionPolicy.Changed")!;
		var second = FinanceAuditNotificationEvents.Find("Finance.RefundPolicy.Changed")!;
		var report = await SeedInboxAsync(owner);
		var concession = await SeedInboxAsync(owner, FinanceAuditNotificationEvents.SelectedStaff, audit: first);
		var refund = await SeedInboxAsync(owner, FinanceAuditNotificationEvents.SelectedStaff, audit: second);
		using var client = CreateClientAs(owner);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Staff");
		await AssertUnreadAsync(client, report);

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			db.Add(new UserScopeAssignment(Guid.NewGuid(), school, userId: owner, academicYearId: Factory.SeededAcademicYearId));
			await unit.CompleteAsync();
		}

		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, first.ViewPermission);
		await AssertUnreadAsync(client, report, concession);
		client.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, second.ViewPermission);
		await AssertUnreadAsync(client, report, refund);
		client.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "none");
		await AssertUnreadAsync(client, report);
	}

	[Fact]
	public async Task Unread_announcements_exclude_cancelled_campaigns_and_the_same_recipient_in_another_school()
	{
		var owner = await CreatePersonalUserAsync();
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		var visible = await SeedAnnouncementAsync(school, owner, CommunicationCampaignStatus.Sent);
		await SeedAnnouncementAsync(school, owner, CommunicationCampaignStatus.Cancelled);
		await SeedAnnouncementAsync(Guid.NewGuid(), owner, CommunicationCampaignStatus.Sent);
		using var client = CreateClientAs(owner);
		await AssertUnreadAsync(client, visible);

		using var read = await client.PostAsync($"{Route}/inbox/{visible}/read", null);
		read.EnsureSuccessStatusCode();
		await AssertUnreadAsync(client);
	}

	private async Task<Guid> SeedAnnouncementAsync(Guid school, Guid owner, CommunicationCampaignStatus status)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var campaign = new CommunicationCampaign(Guid.NewGuid(), school)
		{
			CampaignType = "Announcement", Title = "School update", PublishedAt = DateTimeOffset.UtcNow, Status = status
		};
		var item = NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), school, owner, campaign.Id,
			campaign.Title, "Published announcement", null, null);
		db.AddRange(campaign, item);
		await unit.CompleteAsync();
		return item.Id;
	}

	private async Task AssertUnreadAsync(HttpClient client, params Guid[] expected)
	{
		var context = Factory.Services.GetRequiredService<IHttpContextAccessor>();
		var models = new ConcurrentQueue<IModel>();
		using var reads = new SelectCommandCapture(string.Empty)
		{
			OnModel = model =>
			{
				if (context.HttpContext?.Request.Path == $"{Route}/unread-count")
					models.Enqueue(model);
			}
		};
		var badge = await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count");
		models.ShouldContain(model => model.FindEntityType(typeof(NotificationInboxItem)) != null);
		foreach (var model in models.Distinct())
			model.FindEntityType(typeof(HrReportRun)).ShouldBeNull();

		var inbox = await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox?unreadOnly=true");
		var ids = inbox.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid());
		ids.Order().ShouldBe(expected.Order());
		inbox.GetProperty("totalCount").GetInt64().ShouldBe(expected.LongLength);
		badge!.UnreadCount.ShouldBe(expected.LongLength);
	}
}
