using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Autofac;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.BackgroundWorkers;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Controllers.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Transport;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
public partial class NotificationSelfApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string Route = "/api/communication/notifications/me";

	[Fact]
	public async Task Unread_count_checks_the_active_owner_even_when_the_inbox_is_empty()
	{
		using var active = CreateClientAs(await CreatePersonalUserAsync());
		using var inactive = CreateClientAs(await CreatePersonalUserAsync(active: false));

		(await active.GetFromJsonAsync<JsonElement>($"{Route}/unread-count")).GetProperty("unreadCount").GetInt64().ShouldBe(0);
		using var response = await inactive.GetAsync($"{Route}/unread-count");
		response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	[Fact]
	public async Task Unread_count_excludes_an_unlinked_child_and_another_owner()
	{
		var owner = await CreatePersonalUserAsync();
		await SeedInboxAsync(owner);
		await SeedInboxAsync(owner, "Guardian", Guid.NewGuid());
		await SeedInboxAsync(await CreatePersonalUserAsync());
		using var client = CreateClientAs(owner);

		using var reads = new SelectCommandCapture("NotificationInboxItems");
		(await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count"))!.UnreadCount.ShouldBe(1);
		reads.Commands.Count.ShouldBe(2);
	}

	[Theory]
	[InlineData("guardian", "mother")]
	[InlineData("student", "self")]
	public async Task Unread_count_checks_the_transport_request_and_current_family_link(string account, string relationship)
	{
		var owner = await CreatePersonalUserAsync();
		// A revoked explicit self link must also disable access through the older Student.UserId.
		var student = await SeedLinkedStudentAsync(owner, account, relationship, linkLegacyIdentity: account == "student");
		await ConfirmFamilyAccountsAsync(owner);
		await SeedTransportNoticeAsync(owner, student, account);

		using var client = CreateClientAs(owner);
		using (var links = new SelectCommandCapture("StudentPortalAccountLinks"))
		using (var enrollments = new SelectCommandCapture("StudentEnrollments"))
		{
			(await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count"))!.UnreadCount.ShouldBe(1);
			enrollments.Commands.ShouldBeEmpty();
			if (account == "guardian")
				links.Commands.Single().ShouldContain("NotificationInboxItems");
		}
		await RevokeLinkAsync(owner, student);
		(await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count"))!.UnreadCount.ShouldBe(0);
	}

	[Fact]
	public async Task Unread_count_keeps_staff_transport_permission_separate_from_a_valid_guardian_link()
	{
		var owner = await CreatePersonalUserAsync();
		var student = await SeedLinkedStudentAsync(owner, "guardian", "mother");
		await ConfirmFamilyAccountsAsync(owner);
		await SeedTransportNoticeAsync(owner, student, "staff");
		using var client = CreateClientAs(owner);

		using (var reads = new SelectCommandCapture("NotificationInboxItems"))
		{
			(await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count"))!.UnreadCount.ShouldBe(1);
			reads.Commands.Count.ShouldBe(2);
			var countSql = reads.Commands.Last();
			countSql.ShouldNotContain("StudentPortalAccountLinks");
			countSql.ShouldNotContain("NotificationDispatches");
			countSql.ShouldNotContain("CommunicationCampaigns");
			countSql.ShouldNotContain("SchoolSchedules");
			countSql.ShouldNotContain("FamilyAppointments");
			countSql.ShouldNotContain("FamilySuggestions");
		}
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "none");
		(await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count"))!.UnreadCount.ShouldBe(0);
	}

	private async Task<Guid> SeedTransportNoticeAsync(Guid owner, Guid student, string account, bool grantYearScope = true)
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var request = new TransportCancellationRequest(Guid.NewGuid(), tenantId, Factory.SeededAcademicYearId,
			Factory.SeededMediumId, student, Guid.NewGuid(), Guid.NewGuid(), "Student", owner, new DateOnly(2026, 12, 31), "Moving");
		var message = new TransportRequestMessage(Guid.NewGuid(), tenantId, request.AcademicYearId, student,
			request.Id, Guid.NewGuid(), Guid.NewGuid(), "Staff", "Staff", "Please confirm");
		var noticeId = Guid.NewGuid();
		db.AddRange(request, message, NotificationInboxItem.ForTransportRequestMessage(noticeId, tenantId, owner,
			student, message.Id, account, "/transport"));
		if (account == "staff" && grantYearScope)
			db.Add(new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: owner, academicYearId: request.AcademicYearId));
		await unit.CompleteAsync();
		return noticeId;
	}

	[Theory]
	[InlineData(null, StatusCodes.Status499ClientClosedRequest)]
	[InlineData("replaced request token", StatusCodes.Status499ClientClosedRequest)]
	[InlineData("independent cancellation", StatusCodes.Status500InternalServerError)]
	[InlineData("query failure", StatusCodes.Status500InternalServerError)]
	public async Task Aborting_an_unread_count_preserves_unrelated_errors_and_the_next_count(string? error, int status)
	{
		var owner = await CreatePersonalUserAsync();
		await SeedInboxAsync(owner);
		using var client = CreateClientAs(owner);
		using var reload = new CancellationTokenSource();
		using var independent = new CancellationTokenSource();
		var accessor = Factory.Services.GetRequiredService<IHttpContextAccessor>();
		var completed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
		using (var reads = new SelectCommandCapture("NotificationInboxItems")
		{
			OnModel = _ =>
			{
				var context = accessor.HttpContext;
				if (context?.Request.Path != $"{Route}/unread-count" || reload.IsCancellationRequested) return;
				context.Response.OnCompleted(() =>
				{
					completed.TrySetResult(context.Response.StatusCode);
					return Task.CompletedTask;
				});
				var original = context.RequestAborted;
				reload.Cancel();
				if (error != null) context.RequestAborted = new CancellationToken(true);
				if (error == "replaced request token") original.ThrowIfCancellationRequested();
				if (error == "query failure") throw new InvalidOperationException("Unread query failed.");
				if (error == "independent cancellation")
				{
					independent.Cancel();
					independent.Token.ThrowIfCancellationRequested();
				}
			}
		})
		{
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync($"{Route}/unread-count", reload.Token));
			(await completed.Task.WaitAsync(TimeSpan.FromSeconds(10))).ShouldBe(status);
			if (error == null) reads.Commands.Count.ShouldBe(1);
		}

		(await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count"))!.UnreadCount.ShouldBe(1);
	}

	[Fact]
	public async Task An_independent_cancellation_during_an_unread_query_is_still_an_error()
	{
		using var client = CreateClientAs(await CreatePersonalUserAsync());
		var accessor = Factory.Services.GetRequiredService<IHttpContextAccessor>();
		using var reads = new SelectCommandCapture("NotificationInboxItems")
		{
			OnModel = _ =>
			{
				if (accessor.HttpContext?.Request.Path == $"{Route}/unread-count")
					throw new OperationCanceledException(new CancellationToken(true));
			}
		};

		using var response = await client.GetAsync($"{Route}/unread-count");
		response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
	}

	[Fact]
	public void Cancelled_count_does_not_construct_inbox_preference_or_push_services()
	{
		using var reload = new CancellationTokenSource();
		var http = new DefaultHttpContext { RequestAborted = reload.Token };
		var inbox = new Lazy<INotificationInboxAppService>(() => throw new InvalidOperationException());
		var controller = new NotificationSelfController(inbox, null!, null!);
		controller.ControllerContext = new ControllerContext { HttpContext = http, RouteData = new(), ActionDescriptor = new() };
		var boundToken = http.RequestAborted;
		reload.Cancel();
		http.RequestAborted = new CancellationToken(true);

		var error = Should.Throw<OperationCanceledException>(() => { _ = controller.GetUnreadCountAsync(boundToken); });
		inbox.IsValueCreated.ShouldBeFalse();
		var failure = new ExceptionContext(controller.ControllerContext, []) { Exception = error };
		var action = typeof(NotificationSelfController).GetMethod(nameof(NotificationSelfController.GetUnreadCountAsync))!;
		action.GetCustomAttributes(false).OfType<IExceptionFilter>().Single().OnException(failure);
		failure.ExceptionHandled.ShouldBeTrue();
		failure.Result.ShouldBeOfType<StatusCodeResult>().StatusCode.ShouldBe(StatusCodes.Status499ClientClosedRequest);
	}

	[Fact]
	public void Header_read_services_do_not_construct_student_visibility_or_appraisal_delivery()
	{
		using var scope = Factory.Services.GetRequiredService<ILifetimeScope>().BeginLifetimeScope(builder =>
		{
			builder.Register<NotificationPersonalStudentAccess>(_ => throw new InvalidOperationException());
			builder.Register<HrNotificationCapture>(_ => throw new InvalidOperationException());
		});
		scope.Resolve<INotificationInboxAppService>().ShouldNotBeNull();
		scope.Resolve<IAppraisalAppService>().ShouldNotBeNull();
	}

	[Fact]
	public void The_host_container_resolves_academic_workers_and_their_tenant_services()
	{
		using var scope = Factory.Services.CreateScope();
		scope.ServiceProvider.GetRequiredService<AcademicNotificationDispatchWorker>().ShouldNotBeNull();
		scope.ServiceProvider.GetRequiredService<AcademicNotificationReminderWorker>().ShouldNotBeNull();
		scope.ServiceProvider.GetRequiredService<AcademicNotificationHealthWorker>().ShouldNotBeNull();
		scope.ServiceProvider.GetRequiredService<NotificationQueueHealthReporter>().ShouldNotBeNull();
		scope.ServiceProvider.GetRequiredService<NotificationTenantQueueRunner>().ShouldNotBeNull();
		scope.ServiceProvider.GetRequiredService<INotificationQueueRepository>().ShouldNotBeNull();
		scope.ServiceProvider.GetRequiredService<INotificationDueScheduler>().ShouldNotBeNull();
		scope.ServiceProvider.GetRequiredService<WhatsAppProviderClient>().ShouldNotBeNull();
	}

	[Fact]
	public void The_host_resolves_the_academic_smtp_and_inbox_senders()
	{
		using var scope = Factory.Services.CreateScope();
		scope.ServiceProvider.GetServices<INotificationChannelSender>().Single(x => x.Channel == CommunicationChannelType.Email)
			.ShouldBeOfType<SmtpNotificationChannelSender>();
		scope.ServiceProvider.GetServices<INotificationChannelSender>().Single(x => x.Channel == CommunicationChannelType.InApp)
			.ShouldBeOfType<InAppNotificationChannelSender>();
		scope.ServiceProvider.GetServices<INotificationChannelSender>().Single(x => x.Channel == CommunicationChannelType.WhatsApp)
			.ShouldBeOfType<WhatsAppNotificationChannelSender>();
		scope.ServiceProvider.GetServices<INotificationChannelSender>().Single(x => x.Channel == CommunicationChannelType.MobilePush)
			.ShouldBeOfType<MobilePushNotificationChannelSender>();
		scope.ServiceProvider.GetRequiredService<MobilePushDispatchFanout>().ShouldNotBeNull();
	}

	[Fact]
	public async Task Anonymous_inbox_is_denied_and_missing_push_configuration_is_reported_without_claiming_readiness()
	{
		using var anonymous = CreateAnonymousClient();
		using var denied = await anonymous.GetAsync($"{Route}/inbox"); denied.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		using var client = CreateClientAs(await CreatePersonalUserAsync());
		using var key = await client.GetAsync($"{Route}/push/public-key");
		key.StatusCode.ShouldBe(HttpStatusCode.OK, await key.Content.ReadAsStringAsync());
		var body = await key.Content.ReadFromJsonAsync<JsonElement>();
		body.GetProperty("isConfigured").GetBoolean().ShouldBeFalse();
		body.GetProperty("publicKey").ValueKind.ShouldBe(JsonValueKind.Null);
		body.GetProperty("reasonCode").GetString().ShouldBe("Communication:Notification:ProviderUnavailable");
	}

	[Theory]
	[InlineData("channel")]
	[InlineData("language")]
	[InlineData("quiet-hours")]
	[InlineData("category")]
	public async Task Unsupported_personal_preferences_are_rejected_before_creating_a_row(string field)
	{
		using var client = CreateClientAs(await CreatePersonalUserAsync());
		var input = new Dictionary<string, object?> { ["category"] = "Academic.Homework", ["enabledChannels"] = new[] { 2, 3 },
			["languageCode"] = "en", ["quietHoursEnabled"] = true, ["quietHoursStart"] = "20:00", ["quietHoursEnd"] = "07:00" };
		switch (field) {
			case "channel": input["enabledChannels"] = new[] { 1 }; break;
			case "language": input["languageCode"] = ""; break;
			case "quiet-hours": input["quietHoursEnd"] = "20:00"; break;
			case "category": input["category"] = "Unregistered.Category"; break;
		}
		using var response = await client.PutAsJsonAsync($"{Route}/preferences", input);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
		(await client.GetFromJsonAsync<JsonElement>($"{Route}/preferences")).GetArrayLength().ShouldBe(0);
	}

	[Fact]
	public async Task Preference_options_return_registered_categories_and_current_linked_students_without_staff_access()
	{
		var owner = await CreatePersonalUserAsync();
		var child = await SeedLinkedStudentAsync(owner, "guardian", "mother");
		var revoked = await SeedLinkedStudentAsync(owner, "guardian", "father");
		var unrelated = await SeedLinkedStudentAsync(await CreatePersonalUserAsync(), "student", "self");
		await RevokeLinkAsync(owner, revoked);
		using var client = CreateClientAs(owner);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "none");
		using var response = await client.GetAsync($"{Route}/preferences/options");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		response.Headers.CacheControl?.NoStore.ShouldBe(true);
		var body = await response.Content.ReadFromJsonAsync<JsonElement>();
		var categories = body.GetProperty("categories").EnumerateArray().ToArray();
		categories.Single(x => x.GetProperty("category").GetString() == "Academic.Homework")
			.GetProperty("channels").EnumerateArray().Select(x => x.GetInt32()).ShouldBe([0, 2, 3, 4], ignoreOrder: true);
		categories.Single(x => x.GetProperty("category").GetString() == "Academic.Settings")
			.GetProperty("channels").EnumerateArray().Select(x => x.GetInt32()).ShouldBe([3, 4], ignoreOrder: true);
		var students = body.GetProperty("students").EnumerateArray().ToArray();
		students.ShouldHaveSingleItem().GetProperty("studentId").GetGuid().ShouldBe(child);
		students[0].GetProperty("displayName").GetString().ShouldBe("Notification Fixture");
		(await response.Content.ReadAsStringAsync()).ShouldNotContain(unrelated.ToString());
		using var anonymous = CreateAnonymousClient();
		using var denied = await anonymous.GetAsync($"{Route}/preferences/options");
		denied.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	[Fact]
	public async Task Personal_inbox_and_unread_count_need_active_identity_but_no_staff_permissions_and_are_not_cacheable()
	{
		var userId = await CreatePersonalUserAsync();
		using var client = CreateClientAs(userId);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "none");
		using var inbox = await client.GetAsync($"{Route}/inbox?maxResultCount=5");
		inbox.StatusCode.ShouldBe(HttpStatusCode.OK, await inbox.Content.ReadAsStringAsync());
		(inbox.Headers.CacheControl?.NoStore).ShouldBe(true);
		var page = await inbox.Content.ReadFromJsonAsync<JsonElement>();
		page.GetProperty("totalCount").GetInt64().ShouldBe(0);
		page.GetProperty("items").GetArrayLength().ShouldBe(0);
		using var unread = await client.GetAsync($"{Route}/unread-count");
		unread.StatusCode.ShouldBe(HttpStatusCode.OK);
		(unread.Headers.CacheControl?.NoStore).ShouldBe(true);
		(await unread.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("unreadCount").GetInt64().ShouldBe(0);
	}

	[Fact]
	public async Task Preferences_are_owned_by_the_authenticated_user_and_stale_edits_are_rejected()
	{
		var userId = await CreatePersonalUserAsync();
		using var client = CreateClientAs(userId);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "none");
		using var saved = await client.PutAsJsonAsync($"{Route}/preferences", PreferenceInput());
		saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		var preference = await saved.Content.ReadFromJsonAsync<JsonElement>();
		preference.GetProperty("category").GetString().ShouldBe("Academic.Homework");
		var stamp = preference.GetProperty("concurrencyStamp").GetString();
		stamp.ShouldNotBeNullOrWhiteSpace();
		using var stale = await client.PutAsJsonAsync($"{Route}/preferences", PreferenceInput("stale"));
		stale.StatusCode.ShouldBe(HttpStatusCode.Conflict, await stale.Content.ReadAsStringAsync());
		using var other = CreateClientAs(await CreatePersonalUserAsync());
		var ownRows = await client.GetFromJsonAsync<JsonElement>($"{Route}/preferences");
		ownRows.GetArrayLength().ShouldBe(1);
		(await other.GetFromJsonAsync<JsonElement>($"{Route}/preferences")).GetArrayLength().ShouldBe(0);
	}

	[Fact]
	public async Task Choosing_a_child_preference_cannot_grant_a_student_association()
	{
		using var client = CreateClientAs(await CreatePersonalUserAsync());
		using var response = await client.PutAsJsonAsync($"{Route}/preferences", PreferenceInput(studentId: Guid.NewGuid()));
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
	}

	[Theory]
	[InlineData(false, HttpStatusCode.Forbidden)]
	[InlineData(true, HttpStatusCode.Unauthorized)]
	public async Task Missing_or_inactive_current_tenant_identity_cannot_use_the_personal_api(bool inactive, HttpStatusCode expected)
	{
		var userId = inactive ? await CreatePersonalUserAsync(false) : Guid.NewGuid();
		using var client = CreateClientAs(userId);
		using var response = await client.GetAsync($"{Route}/inbox");
		// EmployeeSessionMiddleware rejects a disabled school login before the inbox checks membership.
		response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
	}

	[Fact]
	public async Task Soft_deleted_login_is_rejected_on_the_next_request()
	{
		var id = await CreatePersonalUserAsync();
		await SeedInboxAsync(id);
		using var client = CreateClientAs(id);
		using var before = await client.GetAsync($"{Route}/inbox");
		before.EnsureSuccessStatusCode();
		(await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count"))!.UnreadCount.ShouldBe(1);

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			db.Users.Remove(await db.Users.SingleAsync(x => x.Id == id));
			await unit.CompleteAsync();
		}

		using var after = await client.GetAsync($"{Route}/inbox");
		after.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		using var count = await client.GetAsync($"{Route}/unread-count");
		count.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
	}

	[Fact]
	public async Task A_user_claim_from_another_tenant_does_not_grant_personal_access()
	{
		using var client = CreateClientAs(await CreatePersonalUserAsync(tenantOverride: Guid.NewGuid()));
		using var response = await client.GetAsync($"{Route}/inbox");
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
		using var count = await client.GetAsync($"{Route}/unread-count");
		count.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	private static object PreferenceInput(string? stamp = null, Guid? studentId = null) => new {
		category = "Academic.Homework", studentId, enabledChannels = new[] { 2, 3 }, languageCode = "en",
		quietHoursEnabled = true, quietHoursStart = "20:00", quietHoursEnd = "07:00", concurrencyStamp = stamp
	};

	private async Task<Guid> CreatePersonalUserAsync(bool active = true, Guid? tenantOverride = null, bool verified = false)
	{
		using var scope = Factory.Services.CreateScope(); var services = scope.ServiceProvider;
		var tenantId = tenantOverride ?? Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var id = Guid.NewGuid(); var user = new IdentityUser(id, $"notification-{id:N}", $"{id:N}@example.test", tenantId);
		user.SetIsActive(active);
		if (verified) user.SetEmailConfirmed(true);
		db.Add(user); await uow.CompleteAsync(); return id;
	}
}
