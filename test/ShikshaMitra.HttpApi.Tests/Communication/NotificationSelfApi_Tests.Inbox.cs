using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Communication.AnnouncementTypes;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

public partial class NotificationSelfApi_Tests
{
	[Theory]
	[InlineData("Meeting")]
	[InlineData("Event")]
	public async Task InApp_School_Schedule_Reaches_Only_The_Selected_Account(string kind)
	{
		const string settingsUrl = "/api/communication/settings/notification-channels";
		var previousChannels = await GetAndReadAsync<int[]>(settingsUrl);
		try
		{
			using var configured = await Client.PutAsJsonAsync(settingsUrl, new[] { (int)CommunicationChannelType.InApp }, JsonOptions);
			configured.EnsureSuccessStatusCode();
			await VerifyInAppSchoolScheduleAsync(kind);
		}
		finally
		{
			using var restored = await Client.PutAsJsonAsync(settingsUrl, previousChannels, JsonOptions);
			restored.EnsureSuccessStatusCode();
		}
	}

	private async Task VerifyInAppSchoolScheduleAsync(string kind)
	{
		var recipient = await CreatePersonalUserAsync();
		var outsider = await CreatePersonalUserAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var id = Guid.NewGuid();
		var title = $"{kind} {id:N}";
		var starts = DateTimeOffset.UtcNow.AddDays(1);
		var slot = new SchoolScheduleSlot("first", starts, starts.AddHours(1));
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>()
				.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var yearId = await db.Set<AcademicYear>().Where(year => year.TenantId == tenantId)
				.Select(year => year.Id).FirstAsync();
			var entry = new SchoolSchedule(id, tenantId, yearId, outsider, DateTimeOffset.UtcNow);
			var state = new SchoolScheduleState
			{
				Form = new SchoolScheduleInput
				{
					Id = id, AcademicYearId = yearId, Kind = kind, Title = title,
					Description = "<p>Bring the programme.</p>", Channels = [CommunicationChannelType.InApp]
				},
				Invitees = [new SchoolScheduleInvitee(recipient, recipient, "Invitee", false)]
			};
			await services.GetRequiredService<SchoolScheduleNotifications>().QueueAsync(entry, state, state.Form,
				state.Invitees, [slot], "Invited", DateTimeOffset.UtcNow);
			state.Save(entry);
			db.Add(entry);
			await unit.CompleteAsync();
		}

		using var receiver = CreateClientAs(recipient);
		using var unselected = CreateClientAs(outsider);
		var own = await receiver.GetFromJsonAsync<JsonElement>($"{Route}/inbox?unreadOnly=true");
		var notice = own.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("title").GetString() == title);
		notice.GetProperty("category").GetString().ShouldBe(NotificationInboxItem.SchoolScheduleSource);
		notice.GetProperty("sourceType").ValueKind.ShouldBe(JsonValueKind.Null);
		notice.GetProperty("sourceId").ValueKind.ShouldBe(JsonValueKind.Null);
		notice.GetProperty("announcementPriority").ValueKind.ShouldBe(JsonValueKind.Null);
		notice.GetProperty("relativeLink").GetString().ShouldBe($"/school-schedule?scheduleId={id:D}");
		notice.GetProperty("body").GetString()!.ShouldEndWith("Bring the programme.");
		var other = await unselected.GetFromJsonAsync<JsonElement>($"{Route}/inbox");
		other.GetProperty("items").EnumerateArray().ShouldNotContain(item => item.GetProperty("title").GetString() == title);
		using var read = await receiver.PostAsync($"{Route}/inbox/{notice.GetProperty("id").GetGuid()}/read", null);
		read.StatusCode.ShouldBe(HttpStatusCode.OK, await read.Content.ReadAsStringAsync());
	}

	[Fact]
	public async Task InApp_Announcement_Reaches_Selected_Teacher_Without_A_Channel_Provider()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var teacher = await EmployeeTestHelper.CreateEmployeeAsync(Client, "Announcement", factory: Factory);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, teacher.Id);
		var outsider = await CreatePersonalUserAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var marker = Guid.NewGuid().ToString("N")[..8];
		var title = $"Teacher announcement {marker}";
		var category = new AnnouncementType(Guid.NewGuid(), tenantId, null, $"Staff notices {marker}");
		const string settingsUrl = "/api/communication/settings/notification-channels";
		var previousChannels = await GetAndReadAsync<int[]>(settingsUrl);
		Guid yearId;
		Guid boardId;
		Guid mediumId;
		Guid stageId;
		Guid[] disabledProviders;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var providers = await db.Set<ChannelProviderSetting>().Where(row => row.TenantId == tenantId &&
				row.Channel == CommunicationChannelType.InApp && row.IsEnabled).ToListAsync();
			disabledProviders = providers.Select(row => row.Id).ToArray();
			foreach (var provider in providers) provider.IsEnabled = false;
			var today = EmployeeTestHelper.SchoolToday.ToDateTime(TimeOnly.MinValue);
			var audienceScope = await (
				from year in db.Set<AcademicYear>()
				join board in db.Set<EducationBoard>() on year.Id equals board.AcademicYearId
				join medium in db.Set<EducationMedium>() on board.Id equals medium.EducationBoardId
				join stage in db.Set<EducationMediumStage>() on medium.Id equals stage.EducationMediumId
				where year.TenantId == tenantId && year.StartDate <= today && today <= year.EndDate
				orderby stage.Id
				select new { Year = year.Id, Board = board.Id, Medium = medium.Id, Stage = stage.Id }).FirstAsync();
			(yearId, boardId, mediumId, stageId) = (audienceScope.Year, audienceScope.Board, audienceScope.Medium, audienceScope.Stage);
			if (stageId != Factory.SeededMediumStageId)
				db.Add(new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: teacher.UserId,
					academicYearId: yearId, educationBoardId: boardId, educationMediumId: mediumId, educationMediumStageId: stageId));
			db.Add(category);
			await unit.CompleteAsync();
		}

		try
		{
			using var configured = await Client.PutAsJsonAsync(settingsUrl, new[] { (int)CommunicationChannelType.InApp }, JsonOptions);
			configured.EnsureSuccessStatusCode();
			var autoGroup = new
			{
				Roles = new[] { "Staff" },
				StaffType = "Teaching",
				BoardIds = new[] { boardId },
				MediumIds = new[] { mediumId },
				OrganizationIds = new[] { stageId }
			};
			var preview = await PostAndReadAsync<AnnouncementComposePreviewDto>($"/api/announcements/audience/preview?academicYearId={yearId}",
				new { AudienceMode = "AutoGroup", AutoGroup = autoGroup, Channels = new[] { CommunicationChannelType.InApp } });
			preview.CanSchedule.ShouldBeTrue(string.Join(", ", preview.Issues));
			preview.Channels.Single().Reachable.ShouldBeGreaterThan(0);

			var now = DateTimeOffset.UtcNow;
			var draft = await PostAndReadAsync<JsonElement>($"/api/announcements?academicYearId={yearId}", new
			{
				Title = title,
				Body = "<p>Bring your teaching notes.</p>",
				Type = new[] { new { Id = category.Id } },
				importance_level = "Urgent",
				AudienceMode = "AutoGroup",
				AutoGroup = autoGroup,
				Channels = new[] { "In-App" },
				ChannelFormats = new[] { new { Channel = CommunicationChannelType.InApp, Body = "Hello {{recipient_name}} ({{employee_code}})\n{{message}}" } },
				StartDate = now.AddMinutes(-1),
				EndDate = now.AddMinutes(30)
			});
			Enum.Parse<CommunicationImportanceLevel>(draft.GetProperty("importanceLevel").ToString(), ignoreCase: true)
				.ShouldBe(CommunicationImportanceLevel.Urgent);
			(draft.TryGetProperty("priorityId", out var catalogPriority) && catalogPriority.ValueKind != JsonValueKind.Null)
				.ShouldBeFalse();
			draft.GetProperty("creatorName").GetString().ShouldNotBeNullOrWhiteSpace();
			using var receiver = CreateClientAs(teacher.UserId!.Value);
			receiver.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
			receiver.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "none");
			using var unselected = CreateClientAs(outsider);
			var before = await receiver.GetFromJsonAsync<JsonElement>($"{Route}/inbox");
			before.GetProperty("items").EnumerateArray().ShouldNotContain(item => item.GetProperty("title").GetString() == title);

			using var published = await Client.PutAsync($"/api/announcements/{draft.GetProperty("id").GetGuid()}/publish?academicYearId={yearId}", null);
			published.StatusCode.ShouldBe(HttpStatusCode.OK, await published.Content.ReadAsStringAsync());
			(await published.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("announcementStatus").GetString().ShouldBe("Delivered");

			var own = await receiver.GetFromJsonAsync<JsonElement>($"{Route}/inbox?unreadOnly=true");
			var notification = own.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("title").GetString() == title);
			notification.GetProperty("category").GetString().ShouldBe(NotificationInboxItem.AnnouncementSource);
			notification.GetProperty("sourceType").ValueKind.ShouldBe(JsonValueKind.Null);
			notification.GetProperty("sourceId").ValueKind.ShouldBe(JsonValueKind.Null);
			notification.GetProperty("announcementPriority").GetString().ShouldBe("Urgent");
			notification.GetProperty("body").GetString()!.ShouldContain($"({teacher.EmployeeCode})");
			notification.GetProperty("body").GetString()!.ShouldEndWith("\nBring your teaching notes.");
			var other = await unselected.GetFromJsonAsync<JsonElement>($"{Route}/inbox");
			other.GetProperty("items").EnumerateArray().ShouldNotContain(item => item.GetProperty("title").GetString() == title);
		}
		finally
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var providers = await db.Set<ChannelProviderSetting>().Where(row => Enumerable.Contains(disabledProviders, row.Id)).ToListAsync();
			foreach (var provider in providers) provider.IsEnabled = true;
			await unit.CompleteAsync();
			using var restored = await Client.PutAsJsonAsync(settingsUrl, previousChannels, JsonOptions);
			restored.EnsureSuccessStatusCode();
		}
	}

	[Fact]
	public async Task Direct_announcement_priorities_and_registered_categories_are_projected_for_owned_inbox_items()
	{
		var owner = await CreatePersonalUserAsync();
		var reportId = await SeedInboxAsync(owner);
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var priorities = new Dictionary<Guid, CommunicationImportanceLevel>();
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			foreach (var priority in Enum.GetValues<CommunicationImportanceLevel>())
			{
				var campaign = new CommunicationCampaign(Guid.NewGuid(), tenantId)
				{
					AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = $"{priority} notice",
					ImportanceLevel = priority, PublishedAt = DateTimeOffset.UtcNow, Status = CommunicationCampaignStatus.Sent
				};
				var item = NotificationInboxItem.ForAnnouncement(Guid.NewGuid(), tenantId, owner, campaign.Id,
					campaign.Title, "Published announcement", null, null);
				db.AddRange(campaign, item);
				priorities.Add(item.Id, priority);
			}
			await uow.CompleteAsync();
		}

		using var client = CreateClientAs(owner);
		var result = await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox?unreadOnly=true");
		result.GetProperty("totalCount").GetInt64().ShouldBe(4);
		(await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count"))!.UnreadCount
			.ShouldBe(result.GetProperty("totalCount").GetInt64());
		var rows = result.GetProperty("items").EnumerateArray().ToArray();
		foreach (var (id, priority) in priorities)
		{
			var row = rows.Single(item => item.GetProperty("id").GetGuid() == id);
			row.GetProperty("announcementPriority").GetString().ShouldBe(priority.ToString());
			row.GetProperty("category").GetString().ShouldBe(NotificationInboxItem.AnnouncementSource);
			row.GetProperty("sourceId").ValueKind.ShouldBe(JsonValueKind.Null);
			row.GetProperty("sourceType").ValueKind.ShouldBe(JsonValueKind.Null);
		}
		var report = rows.Single(item => item.GetProperty("id").GetGuid() == reportId);
		report.GetProperty("category").GetString().ShouldBe("Academic.Report");
		report.GetProperty("announcementPriority").ValueKind.ShouldBe(JsonValueKind.Null);

		var criticalId = priorities.Single(pair => pair.Value == CommunicationImportanceLevel.Critical).Key;
		using var read = await client.PostAsync($"{Route}/inbox/{criticalId}/read", null);
		read.EnsureSuccessStatusCode();
		(await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count"))!.UnreadCount.ShouldBe(3);
		var marked = await read.Content.ReadFromJsonAsync<JsonElement>();
		marked.GetProperty("announcementPriority").GetString().ShouldBe("Critical");
		marked.GetProperty("category").GetString().ShouldBe(NotificationInboxItem.AnnouncementSource);
		using var acknowledgement = await client.PostAsync($"{Route}/inbox/{criticalId}/acknowledge", null);
		acknowledgement.EnsureSuccessStatusCode();
		var category = NotificationInboxItem.AnnouncementSource;
		var history = await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox?category={category}&maxResultCount=1");
		history.GetProperty("totalCount").GetInt64().ShouldBe(3);
		var pendingUrl = $"{Route}/inbox?category={category}&excludeAcknowledgedAnnouncements=true&maxResultCount=1";
		var first = await client.GetFromJsonAsync<JsonElement>(pendingUrl);
		var second = await client.GetFromJsonAsync<JsonElement>($"{pendingUrl}&skipCount=1");
		first.GetProperty("totalCount").GetInt64().ShouldBe(2);
		second.GetProperty("totalCount").GetInt64().ShouldBe(2);
		var pendingIds = new[] { first, second }.SelectMany(page => page.GetProperty("items").EnumerateArray())
			.Select(item => item.GetProperty("id").GetGuid()).ToArray();
		pendingIds.Order().ShouldBe(priorities.Keys.Where(id => id != criticalId).Order());
		var mixed = await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox?excludeAcknowledgedAnnouncements=true");
		mixed.GetProperty("totalCount").GetInt64().ShouldBe(3);
		mixed.GetProperty("items").EnumerateArray().Any(item => item.GetProperty("id").GetGuid() == reportId).ShouldBeTrue();
	}

	[Fact]
	public async Task Parent_And_Student_Keep_Independent_Announcement_Receipts_And_History()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var guardian = await CreatePersonalUserAsync();
		var studentAccount = await CreatePersonalUserAsync();
		var student = await SeedLinkedStudentAsync(guardian, "guardian", "mother");
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var campaignId = Guid.NewGuid();
		var parentInboxId = Guid.NewGuid();
		var studentInboxId = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			foreach (var user in await db.Set<IdentityUser>().Where(user => user.Id == guardian || user.Id == studentAccount).ToListAsync())
				user.SetEmailConfirmed(true);
			db.Add(new StudentPortalAccountLink(Guid.NewGuid(), tenantId, student, studentAccount, "student", "self",
				Guid.Parse(TestAuthHandler.TestUserId)));
			db.Add(new CommunicationCampaign(campaignId, tenantId)
			{
				AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = "Family receipts",
				PublishedAt = DateTimeOffset.UtcNow, Status = CommunicationCampaignStatus.Sent,
				RecipientCount = 2, RequiresAcknowledgement = true
			});
			db.Add(NotificationInboxItem.ForAnnouncement(parentInboxId, tenantId, guardian, campaignId, "Parent notice", "Parent message", student, "guardian"));
			db.Add(NotificationInboxItem.ForAnnouncement(studentInboxId, tenantId, studentAccount, campaignId, "Student notice", "Student message", student, "student"));
			await unit.CompleteAsync();
		}

		using var parent = CreateClientAs(guardian);
		using var learner = CreateClientAs(studentAccount);
		var historyUrl = $"{Route}/inbox?category={NotificationInboxItem.AnnouncementSource}";
		var pendingUrl = $"{historyUrl}&excludeAcknowledgedAnnouncements=true";
		(await parent.GetFromJsonAsync<JsonElement>(pendingUrl)).GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(parentInboxId);
		(await learner.GetFromJsonAsync<JsonElement>(pendingUrl)).GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(studentInboxId);
		using var parentRead = await parent.PostAsync($"{Route}/inbox/{parentInboxId}/read", null);
		parentRead.EnsureSuccessStatusCode();
		(await parentRead.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("acknowledgedAt").ValueKind.ShouldBe(JsonValueKind.Null);
		using var acknowledge = await parent.PostAsync($"{Route}/inbox/{parentInboxId}/acknowledge", null);
		acknowledge.EnsureSuccessStatusCode();
		var timestamp = (await acknowledge.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("acknowledgedAt").GetString();
		using var retry = await parent.PostAsync($"{Route}/inbox/{parentInboxId}/acknowledge", null);
		retry.EnsureSuccessStatusCode();
		(await retry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("acknowledgedAt").GetString().ShouldBe(timestamp);
		(await parent.GetFromJsonAsync<JsonElement>(pendingUrl)).GetProperty("totalCount").GetInt64().ShouldBe(0);
		(await parent.GetFromJsonAsync<JsonElement>(historyUrl)).GetProperty("items").EnumerateArray().Single().GetProperty("acknowledgedAt").GetString().ShouldBe(timestamp);
		(await learner.GetFromJsonAsync<JsonElement>(pendingUrl)).GetProperty("items").EnumerateArray().Single().GetProperty("acknowledgedAt").ValueKind.ShouldBe(JsonValueKind.Null);
		using var studentAck = await learner.PostAsync($"{Route}/inbox/{studentInboxId}/acknowledge", null);
		studentAck.EnsureSuccessStatusCode();
		var detail = await GetAndReadAsync<CommunicationCampaignDto>($"/api/announcements/{campaignId}?academicYearId={Factory.SeededAcademicYearId}");
		detail.AnnouncementReceiptSummary!.InAppSentCount.ShouldBe(2);
		detail.AnnouncementReceiptSummary.ReadCount.ShouldBe(2);
		detail.AnnouncementReceiptSummary.AcknowledgedCount.ShouldBe(2);
	}

	[Fact]
	public async Task Published_InApp_Announcement_Is_Acknowledgable_Only_In_The_Recipients_Inbox()
	{
		var owner = await CreatePersonalUserAsync();
		var outsider = await CreatePersonalUserAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			if (!await db.Set<ChannelProviderSetting>().AnyAsync(row => row.TenantId == tenantId &&
				row.Channel == CommunicationChannelType.InApp && row.ProviderName == "Internal"))
				db.Add(new ChannelProviderSetting(Guid.NewGuid(), tenantId)
				{
					Channel = CommunicationChannelType.InApp, ProviderName = "Internal", IsEnabled = true,
					IsDefault = true, Status = CommunicationProviderStatus.Enabled
				});
			await unit.CompleteAsync();
		}

		const string title = "Personal school announcement";
		const string settingsUrl = "/api/communication/settings/notification-channels";
		var year = Factory.SeededAcademicYearId;
		var previousChannels = await GetAndReadAsync<int[]>(settingsUrl);
		using var configured = await Client.PutAsJsonAsync(settingsUrl, new[] { (int)CommunicationChannelType.InApp }, JsonOptions);
		configured.EnsureSuccessStatusCode();
		try
		{
			var files = new[] { "Guidelines.pdf", "Schedule.pdf" };
			var attachments = new List<CommunicationAttachmentDto>();
			foreach (var file in files)
			{
				using var upload = new MultipartFormDataContent();
				upload.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(file)), "file", file);
				using var uploaded = await Client.PostAsync("/api/files", upload);
				uploaded.EnsureSuccessStatusCode();
				var storedName = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetString();
				attachments.Add(new CommunicationAttachmentDto { Name = file, Url = $"/api/files/{storedName}", ContentType = "application/pdf" });
			}

			var draft = await PostAndReadAsync<JsonElement>($"/api/announcements?academicYearId={year}", new
			{
				Title = title,
				Body = "<p>Bring your notebook.</p>",
				UserIds = new[] { owner },
				Channels = new[] { "In-App" },
				RequiresAcknowledgement = true,
				Attachments = attachments
			});
			using var published = await Client.PutAsync($"/api/announcements/{draft.GetProperty("id").GetGuid()}/publish?academicYearId={year}", null);
			published.StatusCode.ShouldBe(HttpStatusCode.OK, await published.Content.ReadAsStringAsync());
			(await published.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("announcementStatus").GetString().ShouldBe("Delivered");

			using var recipient = CreateClientAs(owner);
			var row = (await recipient.GetFromJsonAsync<JsonElement>($"{Route}/inbox")).GetProperty("items").EnumerateArray()
				.Single(item => item.GetProperty("title").GetString() == title);
			row.GetProperty("body").GetString().ShouldBe("Bring your notebook.");
			row.GetProperty("announcementPriority").GetString().ShouldBe("Normal");
			row.GetProperty("requiresAcknowledgement").GetBoolean().ShouldBeTrue();
			var inboxId = row.GetProperty("id").GetGuid();
			using var unrelated = CreateClientAs(outsider);
			using var refused = await unrelated.PostAsync($"{Route}/inbox/{inboxId}/acknowledge", null);
			refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
			using var acknowledgement = await recipient.PostAsync($"{Route}/inbox/{inboxId}/acknowledge", null);
			acknowledgement.EnsureSuccessStatusCode();
			var acknowledged = await acknowledgement.Content.ReadFromJsonAsync<JsonElement>();
			acknowledged.GetProperty("announcementPriority").GetString().ShouldBe("Normal");
			acknowledged.GetProperty("category").GetString().ShouldBe(NotificationInboxItem.AnnouncementSource);

			row.GetProperty("hasAnnouncementDocuments").GetBoolean().ShouldBeTrue();
			row.GetProperty("relativeLink").GetString().ShouldBe($"/dashboard?openNotifications=1&announcementDocuments={inboxId:D}");

			var url = $"{Route}/inbox/{inboxId}/announcement-documents";
			var documents = await recipient.GetFromJsonAsync<AnnouncementNotificationDocumentDto[]>(url);
			documents!.Select(file => file.Name).ToArray().ShouldBe(files);
			using var download = await recipient.GetAsync($"{url}/1");
			download.EnsureSuccessStatusCode();
			(await download.Content.ReadAsStringAsync()).ShouldBe(files[1]);

			using var deniedList = await unrelated.GetAsync(url);
			deniedList.StatusCode.ShouldBe(HttpStatusCode.NotFound);
			using var deniedDownload = await unrelated.GetAsync($"{url}/1");
			deniedDownload.StatusCode.ShouldBe(HttpStatusCode.NotFound);
			using var missingDocument = await recipient.GetAsync($"{url}/2");
			missingDocument.StatusCode.ShouldBe(HttpStatusCode.NotFound);

			var id = draft.GetProperty("id").GetGuid();
			using var removal = await Client.PutAsJsonAsync($"/api/announcements/{id}/remove?academicYearId={year}",
				new { Reason = "Test announcement is no longer needed." }, JsonOptions);
			removal.StatusCode.ShouldBe(HttpStatusCode.NoContent);
			using var removedDocuments = await recipient.GetAsync(url);
			removedDocuments.StatusCode.ShouldBe(HttpStatusCode.NotFound);
			var worklist = $"/api/announcements/worklist?academicYearId={year}&search={Uri.EscapeDataString(title)}";
			var active = await GetAndReadAsync<AnnouncementWorklistResult>(worklist);
			active.Items.ShouldBeEmpty();
			active.Counts["All"].ShouldBe(0);
			active.Counts["Deleted"].ShouldBe(1);
			var deleted = await GetAndReadAsync<AnnouncementWorklistResult>($"{worklist}&status=Deleted");
			deleted.Items.Single().Id.ShouldBe(id);
			var recipientItems = (await recipient.GetFromJsonAsync<JsonElement>($"{Route}/inbox")).GetProperty("items");
			recipientItems.EnumerateArray().Any(item => item.GetProperty("id").GetGuid() == inboxId).ShouldBeFalse();
		}
		finally
		{
			using var restored = await Client.PutAsJsonAsync(settingsUrl, previousChannels, JsonOptions);
			restored.EnsureSuccessStatusCode();
		}
	}

	[Fact]
	public async Task Action_priority_uses_the_linked_campaign_and_survives_marking_it_read()
	{
		var owner = await CreatePersonalUserAsync();
		var required = await SeedInboxAsync(owner, requiresAcknowledgement: true);
		var ordinary = await SeedInboxAsync(owner);
		using var client = CreateClientAs(owner);
		using var read = await client.PostAsync($"{Route}/inbox/{required}/read", null);
		read.EnsureSuccessStatusCode();
		var ordered = (await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox?prioritizeActions=true"))
			.GetProperty("items").EnumerateArray().ToArray();
		ordered.Select(row => row.GetProperty("id").GetGuid()).ShouldBe(new[] { required, ordinary });
		ordered[0].GetProperty("requiresAcknowledgement").GetBoolean().ShouldBeTrue();
		ordered[1].GetProperty("requiresAcknowledgement").GetBoolean().ShouldBeFalse();
		using var acknowledgment = await client.PostAsync($"{Route}/inbox/{required}/acknowledge", null);
		acknowledgment.EnsureSuccessStatusCode();
		var after = (await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox?prioritizeActions=true"))
			.GetProperty("items").EnumerateArray().ToArray();
		after[0].GetProperty("id").GetGuid().ShouldBe(ordinary);
	}

	[Fact]
	public async Task Pending_guardian_review_suspends_existing_child_inbox_access_until_the_review_is_resolved()
	{
		var owner = await CreatePersonalUserAsync(); var studentId = await SeedLinkedStudentAsync(owner, "guardian", "mother");
		await SeedInboxAsync(owner, "Guardian", studentId);
		using var client = CreateClientAs(owner);
		(await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count"))!.UnreadCount.ShouldBe(1);
		(await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox")).GetProperty("items").GetArrayLength().ShouldBe(1);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			db.Add(new StudentGuardianAccessReview(Guid.NewGuid(), Guid.Parse(TestAuthHandler.TestTenantId), studentId,
				Guid.NewGuid(), "[]", "SuspendUntilReview")); await uow.CompleteAsync();
		}
		(await client.GetFromJsonAsync<NotificationUnreadCountDto>($"{Route}/unread-count"))!.UnreadCount.ShouldBe(0);
		(await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox")).GetProperty("items").GetArrayLength().ShouldBe(0);
		(await client.GetFromJsonAsync<JsonElement>($"{Route}/preferences/options"))
			.GetProperty("students").GetArrayLength().ShouldBe(0);
		using var denied = await client.PutAsJsonAsync($"{Route}/preferences", PreferenceInput(studentId: studentId));
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await denied.Content.ReadAsStringAsync());
	}

	[Fact]
	public async Task Another_user_cannot_list_read_or_acknowledge_an_owned_inbox_item()
	{
		var owner = await CreatePersonalUserAsync(); var itemId = await SeedInboxAsync(owner);
		using var client = CreateClientAs(owner);
		using var other = CreateClientAs(await CreatePersonalUserAsync());
		var own = await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox");
		var item = own.GetProperty("items").EnumerateArray().Single();
		item.GetProperty("id").GetGuid().ShouldBe(itemId);
		item.GetProperty("category").GetString().ShouldBe("Academic.Report");
		item.GetProperty("sourceType").ValueKind.ShouldBe(JsonValueKind.Null);
		item.GetProperty("eventKey").ValueKind.ShouldBe(JsonValueKind.Null);
		item.GetProperty("announcementPriority").ValueKind.ShouldBe(JsonValueKind.Null);
		var foreign = await other.GetFromJsonAsync<JsonElement>($"{Route}/inbox");
		foreign.GetProperty("items").GetArrayLength().ShouldBe(0);
		foreach (var action in new[] { "read", "acknowledge" })
		{
			using var forbidden = await other.PostAsync($"{Route}/inbox/{itemId}/{action}", null);
			forbidden.StatusCode.ShouldBe(HttpStatusCode.NotFound, await forbidden.Content.ReadAsStringAsync());
		}
		(await client.GetFromJsonAsync<JsonElement>($"{Route}/unread-count")).GetProperty("unreadCount").GetInt64().ShouldBe(1);
		using var valid = await client.PostAsync($"{Route}/inbox/{itemId}/read", null);
		valid.StatusCode.ShouldBe(HttpStatusCode.OK, await valid.Content.ReadAsStringAsync());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Reading_does_not_acknowledge_and_repeated_explicit_actions_preserve_the_first_timestamp(bool acknowledgeFirst)
	{
		var owner = await CreatePersonalUserAsync(); var itemId = await SeedInboxAsync(owner);
		using var client = CreateClientAs(owner);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "none");
		var action = acknowledgeFirst ? "acknowledge" : "read";
		using var response = await client.PostAsync($"{Route}/inbox/{itemId}/{action}", null);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var first = await response.Content.ReadFromJsonAsync<JsonElement>();
		first.GetProperty("readAt").ValueKind.ShouldBe(JsonValueKind.String);
		first.GetProperty("acknowledgedAt").ValueKind.ShouldBe(acknowledgeFirst ? JsonValueKind.String : JsonValueKind.Null);
		using var repeated = await client.PostAsync($"{Route}/inbox/{itemId}/{action}", null);
		repeated.StatusCode.ShouldBe(HttpStatusCode.OK);
		var second = await repeated.Content.ReadFromJsonAsync<JsonElement>();
		second.GetProperty("readAt").GetString().ShouldBe(first.GetProperty("readAt").GetString());
		second.GetProperty("acknowledgedAt").ToString().ShouldBe(first.GetProperty("acknowledgedAt").ToString());
		(await client.GetFromJsonAsync<JsonElement>($"{Route}/unread-count")).GetProperty("unreadCount").GetInt64().ShouldBe(0);
		if (!acknowledgeFirst)
		{
			using var acknowledgement = await client.PostAsync($"{Route}/inbox/{itemId}/acknowledge", null);
			acknowledgement.StatusCode.ShouldBe(HttpStatusCode.OK);
			var final = await acknowledgement.Content.ReadFromJsonAsync<JsonElement>();
			final.GetProperty("readAt").GetString().ShouldBe(first.GetProperty("readAt").GetString());
			final.GetProperty("acknowledgedAt").ValueKind.ShouldBe(JsonValueKind.String);
		}
	}

	[Theory]
	[InlineData("guardian", "mother", "Guardian")]
	[InlineData("student", "self", "StudentAccount")]
	public async Task Revoking_a_verified_association_hides_child_content_and_preferences_and_blocks_mutations(string type, string relationship, string kind)
	{
		var owner = await CreatePersonalUserAsync(verified: true); var studentId = await SeedLinkedStudentAsync(owner, type, relationship);
		var itemId = await SeedInboxAsync(owner, kind, studentId);
		using var client = CreateClientAs(owner);
		var before = await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox");
		before.GetProperty("items").GetArrayLength().ShouldBe(1);
		var academicNotice = before.GetProperty("items").EnumerateArray().Single();
		academicNotice.GetProperty("sourceType").GetString().ShouldBe("Academic.Homework");
		academicNotice.GetProperty("sourceId").GetGuid().ShouldNotBe(Guid.Empty);
		academicNotice.GetProperty("studentId").GetGuid().ShouldBe(studentId);
		academicNotice.GetProperty("eventKey").GetString().ShouldBe("Academic.Homework.Published");
		using var preference = await client.PutAsJsonAsync($"{Route}/preferences", PreferenceInput(studentId: studentId));
		preference.StatusCode.ShouldBe(HttpStatusCode.OK, await preference.Content.ReadAsStringAsync());
		await RevokeLinkAsync(owner, studentId);
		var after = await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox");
		after.GetProperty("items").GetArrayLength().ShouldBe(0);
		(await client.GetFromJsonAsync<JsonElement>($"{Route}/preferences")).GetArrayLength().ShouldBe(0);
		(await client.GetFromJsonAsync<JsonElement>($"{Route}/unread-count")).GetProperty("unreadCount").GetInt64().ShouldBe(0);
		using var read = await client.PostAsync($"{Route}/inbox/{itemId}/read", null);
		read.StatusCode.ShouldBe(HttpStatusCode.NotFound, await read.Content.ReadAsStringAsync());
		using var denied = await client.PutAsJsonAsync($"{Route}/preferences", PreferenceInput(studentId: studentId));
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await denied.Content.ReadAsStringAsync());
	}

	[Theory]
	[InlineData("Academic.Homework", "Academic.Homework.FeedbackReleased")]
	[InlineData("Academic.Assignment", "Academic.Assignment.Due")]
	[InlineData("Academic.Exam", "Academic.Exam.TimetablePublished")]
	[InlineData("Academic.Result", "Academic.Result.Published")]
	[InlineData("Academic.Timetable", "Academic.Timetable.Changed")]
	[InlineData("Academic.Calendar", "Academic.Calendar.EventReminder")]
	public async Task Family_academic_inbox_and_read_receipt_return_the_linked_record_only_to_its_owner(string sourceType,
		string eventKey)
	{
		var owner = await CreatePersonalUserAsync(verified: true);
		var outsider = await CreatePersonalUserAsync(verified: true);
		var student = await SeedLinkedStudentAsync(owner, "guardian", "mother");
		var sourceId = Guid.NewGuid();
		var itemId = await SeedInboxAsync(owner, "Guardian", student, sourceTypeOverride: sourceType,
			eventKeyOverride: eventKey, recordId: sourceId);
		using var client = CreateClientAs(owner);
		using var other = CreateClientAs(outsider);
		// The receipt endpoint is POST; the inbox item must have the same metadata before and after it.
		var page = await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox");
		var item = page.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == itemId);
		item.GetProperty("sourceId").GetGuid().ShouldBe(sourceId);
		item.GetProperty("sourceType").GetString().ShouldBe(sourceType);
		item.GetProperty("studentId").GetGuid().ShouldBe(student);
		item.GetProperty("eventKey").GetString().ShouldBe(eventKey);
		using var read = await client.PostAsync($"{Route}/inbox/{itemId}/read", null);
		read.EnsureSuccessStatusCode();
		var receipt = (await read.Content.ReadFromJsonAsync<NotificationInboxItemDto>())!;
		receipt.SourceId.ShouldBe(sourceId);
		receipt.SourceType.ShouldBe(sourceType);
		receipt.StudentId.ShouldBe(student);
		receipt.ReadAt.ShouldNotBeNull();
		var outside = await other.GetFromJsonAsync<JsonElement>($"{Route}/inbox");
		outside.GetProperty("items").EnumerateArray().ShouldNotContain(row => row.GetProperty("id").GetGuid() == itemId);
		using var forbidden = await other.PostAsync($"{Route}/inbox/{itemId}/read", null);
		forbidden.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Theory]
	[InlineData("Requester", true)]
	[InlineData("Guardian", false)]
	public async Task Non_family_recipient_does_not_receive_academic_navigation_ids(string recipientKind, bool verified)
	{
		var owner = await CreatePersonalUserAsync(verified: verified);
		var student = recipientKind == "Guardian"
			? await SeedLinkedStudentAsync(owner, "guardian", "mother") : Guid.NewGuid();
		var itemId = await SeedInboxAsync(owner, recipientKind, student);
		using var client = CreateClientAs(owner);
		var page = await client.GetFromJsonAsync<JsonElement>($"{Route}/inbox");
		var item = page.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == itemId);
		item.GetProperty("sourceType").ValueKind.ShouldBe(JsonValueKind.Null);
		item.GetProperty("sourceId").ValueKind.ShouldBe(JsonValueKind.Null);
		item.GetProperty("studentId").ValueKind.ShouldBe(JsonValueKind.Null);
	}

	private async Task<Guid> SeedInboxAsync(Guid owner, string kind = "Requester", Guid? studentId = null,
		bool requiresAcknowledgement = false, FinanceAuditNotificationEvent? audit = null, string? sourceTypeOverride = null,
		string? eventKeyOverride = null, Guid? recordId = null)
	{
		using var scope = Factory.Services.CreateScope(); var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var eventKey = audit?.Key ?? eventKeyOverride ?? (studentId.HasValue ? "Academic.Homework.Published" : "Academic.Report.ExportReady");
		var sourceType = audit != null ? FinanceAuditNotificationEvents.Source :
			sourceTypeOverride ?? (studentId.HasValue ? "Academic.Homework" : "Academic.Report");
		var rule = await db.Set<NotificationRule>().SingleOrDefaultAsync(x => x.TenantId == tenantId && x.EventKey == eventKey && x.ScopeKey == "school");
		if (rule == null) { rule = new(Guid.NewGuid(), tenantId, eventKey, NotificationRuleScope.Create()); db.Add(rule); }
		var header = new CommunicationTemplate(Guid.NewGuid(), tenantId) { TemplateName = "Personal inbox fixture" };
		var revision = new CommunicationTemplateRevision(Guid.NewGuid(), tenantId, header.Id, 1, eventKey, kind,
			CommunicationChannelType.InApp, "en", "Private update", "Owned content", 1);
		revision.Publish(owner, DateTimeOffset.UtcNow);
		var sourceId = recordId ?? Guid.NewGuid(); var logical = Guid.NewGuid().ToString("N");
		if (audit != null)
			db.Add(new FinanceAuditEvent(sourceId, tenantId, Factory.SeededAcademicYearId, "finance", audit.EntityType,
				Guid.NewGuid(), audit.Category, audit.Action, studentId, null, null, null, owner, null, null,
				DateTime.UtcNow, "Notification test"));
		var intent = new NotificationIntent(Guid.NewGuid(), tenantId, rule.Id, 1, eventKey, sourceType, sourceId, "1", logical,
			DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "[]", "[]");
		var dispatch = new NotificationDispatch(Guid.NewGuid(), tenantId, intent.Id, revision.Id, "{}", "user", CommunicationChannelType.InApp,
			logical, "protected-fixture", logical, logical, DateTimeOffset.UtcNow);
		if (requiresAcknowledgement)
		{
			var campaign = new CommunicationCampaign(Guid.NewGuid(), tenantId) { RequiresAcknowledgement = true };
			db.Add(campaign);
			dispatch.BindPlanningEvidence(campaign.Id, Guid.NewGuid(), null);
		}
		db.Entry(dispatch).Property(x => x.Status).CurrentValue = NotificationDispatchState.Delivered;
		var item = new NotificationInboxItem(Guid.NewGuid(), tenantId, owner, dispatch.Id, sourceType, sourceId,
			studentId.HasValue ? $"student:{studentId:N}" : "user", logical, "Private update", "Owned content", "/academic/notification", studentId);
		db.AddRange(header, revision, intent, dispatch, item); await uow.CompleteAsync(); return item.Id;
	}

	private async Task<Guid> SeedLinkedStudentAsync(Guid owner, string type, string relationship, bool linkLegacyIdentity = false)
	{
		using var scope = Factory.Services.CreateScope(); var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var student = new Student(Guid.NewGuid(), tenantId, "Notification", null, "Fixture", Factory.SeededAcademicYearId,
			Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId, Factory.SeededStandardId, Factory.SeededDivisionId,
			status: StudentLifeCycleStatusEnum.Enrolled);
		if (linkLegacyIdentity) student.LinkUser(owner);
		db.Add(student); db.Add(new StudentPortalAccountLink(Guid.NewGuid(), tenantId, student.Id, owner, type, relationship,
			Guid.Parse(TestAuthHandler.TestUserId))); await uow.CompleteAsync(); return student.Id;
	}

	private async Task RevokeLinkAsync(Guid owner, Guid studentId)
	{
		using var scope = Factory.Services.CreateScope(); var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var link = await db.Set<StudentPortalAccountLink>().SingleAsync(x => x.StudentId == studentId && x.UserId == owner);
		link.IsDeleted = true; await uow.CompleteAsync();
	}
}
