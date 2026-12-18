using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using ShikshaMitra.Communication;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students.Notifications;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp.Application.Dtos;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async System.Threading.Tasks.Task Transport_notification_catalogue_requires_permission_and_lists_its_own_events()
	{
		const string url = "/api/transport/notifications/catalogue";
		using var denied = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubModulePermissions.ApplicationManagement);
		using var response = await denied.GetAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var result = await Client.GetFromJsonAsync<StudentNotificationCatalogueDto>(url, JsonOptions);
		result.ShouldNotBeNull();
		result.Events.Select(x => x.Definition.EventKey).OrderBy(x => x).ShouldBe(new[]
		{
			TransportNotificationEventKeys.Approved, TransportNotificationEventKeys.Rejected,
			TransportNotificationEventKeys.DriverAssigned, TransportNotificationEventKeys.MaintenanceRecorded
		}.OrderBy(x => x));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async System.Threading.Tasks.Task Transport_notification_rule_uses_a_published_transport_template()
	{
		const string root = "/api/transport/notifications";
		const string eventKey = TransportNotificationEventKeys.DriverAssigned;
		using var initialize = await Client.PostAsJsonAsync($"{root}/templates/initialize-defaults", new { eventKey }, JsonOptions);
		initialize.StatusCode.ShouldBe(HttpStatusCode.OK);
		var list = await Client.GetFromJsonAsync<PagedResultDto<NotificationTemplateDto>>($"{root}/templates?eventKey={eventKey}", JsonOptions);
		list.ShouldNotBeNull();
		var draft = list.Items.Single();
		draft.RecipientKind.ShouldBe(TransportNotificationEventKeys.Driver);
		using var publish = await Client.PostAsJsonAsync($"{root}/templates/{draft.TemplateId}/publish",
			new NotificationTemplateRevisionCommandDto(draft.RevisionId, draft.ConcurrencyStamp), JsonOptions);
		publish.StatusCode.ShouldBe(HttpStatusCode.OK);

		var scope = new AcademicNotificationScopeDto(Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId);
		var ruleUrl = $"{root}/rules/{eventKey}";
		using var save = await Client.PutAsJsonAsync(ruleUrl, new SaveTransportNotificationRuleDto(scope, true, draft.TemplateId, null), JsonOptions);
		save.StatusCode.ShouldBe(HttpStatusCode.OK);
		var rule = await save.Content.ReadFromJsonAsync<AcademicNotificationRuleDto>(JsonOptions);
		rule.ShouldNotBeNull();
		try
		{
			rule.Enabled.ShouldBeTrue();
			rule.Configuration!.StaffAudienceSelectors.ShouldContain(TransportNotificationEventKeys.Driver);
			var rules = await Client.GetFromJsonAsync<PagedResultDto<AcademicNotificationRuleListItemDto>>(
				$"{root}/rules?eventKey={eventKey}&academicYearId={Factory.SeededAcademicYearId}&boardId={Factory.SeededBoardId}&mediumId={Factory.SeededMediumId}", JsonOptions);
			rules.ShouldNotBeNull();
			rules.Items.Single().EffectiveRule!.Id.ShouldBe(rule.Id);
		}
		finally
		{
			using var disable = await Client.PutAsJsonAsync(ruleUrl,
				new SaveTransportNotificationRuleDto(scope, false, draft.TemplateId, rule.ConcurrencyStamp), JsonOptions);
			disable.StatusCode.ShouldBe(HttpStatusCode.OK);
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async System.Threading.Tasks.Task Transport_notification_template_lifecycle_preserves_published_version()
	{
		const string root = "/api/transport/notifications/templates";
		const string eventKey = TransportNotificationEventKeys.Rejected;
		const string body = "Transport request updated by {{school_name}}.";
		var create = new CreateNotificationTemplateDto(eventKey, "Guardian", CommunicationChannelType.InApp, "en",
			"QA request notice", "Request update", body);
		using var preview = await Client.PostAsJsonAsync($"{root}/preview",
			new PreviewNotificationTemplateDraftDto(eventKey, "Guardian", CommunicationChannelType.InApp, "en", create.Subject, body), JsonOptions);
		preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
		(await preview.Content.ReadFromJsonAsync<NotificationTemplatePreviewDto>(JsonOptions))!.Rendered.IsSuccess.ShouldBeTrue();
		using var created = await Client.PostAsJsonAsync(root, create, JsonOptions);
		created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
		var draft = (await created.Content.ReadFromJsonAsync<NotificationTemplateDto>(JsonOptions))!;
		draft.IsPublished.ShouldBeFalse();
		var path = $"{root}/{draft.TemplateId}";
		var edit = new UpdateNotificationTemplateDraftDto(draft.RevisionId, "Revised request", body, draft.ConcurrencyStamp);
		using var updated = await Client.PutAsJsonAsync($"{path}/draft", edit, JsonOptions);
		updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
		draft = (await updated.Content.ReadFromJsonAsync<NotificationTemplateDto>(JsonOptions))!;
		using var stale = await Client.PutAsJsonAsync($"{path}/draft", edit, JsonOptions);
		stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		using var published = await Client.PostAsJsonAsync($"{path}/publish",
			new NotificationTemplateRevisionCommandDto(draft.RevisionId, draft.ConcurrencyStamp), JsonOptions);
		published.StatusCode.ShouldBe(HttpStatusCode.OK, await published.Content.ReadAsStringAsync());
		var active = (await published.Content.ReadFromJsonAsync<NotificationTemplateDto>(JsonOptions))!;
		active.IsPublished.ShouldBeTrue();
		using var next = await Client.PostAsJsonAsync(root, create with
		{
			ExistingTemplateId = active.TemplateId, HeaderConcurrencyStamp = active.HeaderConcurrencyStamp
		}, JsonOptions);
		next.StatusCode.ShouldBe(HttpStatusCode.OK, await next.Content.ReadAsStringAsync());
		var revision = (await next.Content.ReadFromJsonAsync<NotificationTemplateDto>(JsonOptions))!;
		var command = new NotificationTemplateRevisionCommandDto(revision.RevisionId, revision.ConcurrencyStamp);
		using var viewer = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport.Notification.View);
		using var denied = await viewer.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"{path}/draft") { Content = JsonContent.Create(command) });
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var deleted = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"{path}/draft") { Content = JsonContent.Create(command) });
		deleted.IsSuccessStatusCode.ShouldBeTrue(await deleted.Content.ReadAsStringAsync());
		var versions = await Client.GetFromJsonAsync<NotificationTemplateDto[]>($"{path}/history", JsonOptions);
		versions!.ShouldHaveSingleItem().RevisionId.ShouldBe(active.RevisionId);
	}
}
