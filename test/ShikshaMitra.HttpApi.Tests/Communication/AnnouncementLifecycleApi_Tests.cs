using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Communication)]
public class AnnouncementLifecycleApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private string ScopedUrl(string suffix = "") => $"/api/announcements{suffix}?academicYearId={Factory.SeededAcademicYearId}";

	[Theory]
	[InlineData(CommunicationDeliveryStatus.Sent, false, "Delivered")]
	[InlineData(CommunicationDeliveryStatus.Sent, true, "Completed")]
	[InlineData(CommunicationDeliveryStatus.Queued, false, "Scheduled")]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Mixed_Delivery_Uses_The_Sent_Attempt_To_Classify_An_Announcement(
		CommunicationDeliveryStatus attemptStatus, bool pastDue, string expectedStatus)
	{
		var title = $"Mixed delivery {Guid.NewGuid():N}";
		var id = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var now = DateTimeOffset.UtcNow;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>()
				.InsertAsync(new CommunicationCampaign(id, tenantId)
				{
					AcademicYearId = Factory.SeededAcademicYearId, CampaignType = "Announcement", Title = title,
					Status = CommunicationCampaignStatus.PartiallyFailed, FailedCount = 1,
					ScheduledAt = now.AddMinutes(-10), PublishedAt = now.AddMinutes(-9),
					DueAt = pastDue ? now.AddMinutes(-5) : now.AddMinutes(10)
				});
			var attempts = services.GetRequiredService<IRepository<DeliveryAttempt, Guid>>();
			await attempts.InsertAsync(new DeliveryAttempt(Guid.NewGuid(), tenantId)
			{
				CampaignId = id, Channel = CommunicationChannelType.Email, Status = attemptStatus
			});
			await attempts.InsertAsync(new DeliveryAttempt(Guid.NewGuid(), tenantId)
			{
				CampaignId = id, Channel = CommunicationChannelType.Email,
				Status = CommunicationDeliveryStatus.Skipped, ErrorCode = "DESTINATION_MISSING"
			});
			await unit.CompleteAsync();
		}

		var detail = await GetAndReadAsync<CommunicationCampaignDto>(ScopedUrl($"/{id}"));
		detail.AnnouncementStatus.ShouldBe(expectedStatus);
		detail.Status.ShouldBe(CommunicationCampaignStatus.PartiallyFailed);
		detail.FailedCount.ShouldBe(1);

		var worklist = await GetAndReadAsync<AnnouncementWorklistResult>(
			$"{ScopedUrl("/worklist")}&search={Uri.EscapeDataString(title)}&status={expectedStatus}");
		worklist.Counts[expectedStatus].ShouldBe(1);
		var row = worklist.Items.Single();
		row.Id.ShouldBe(id);
		row.AnnouncementStatus.ShouldBe(expectedStatus);
	}

	[Theory]
	[InlineData("publish")]
	[InlineData("schedule")]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Submitting_A_Title_Only_Draft_Returns_Field_Errors_And_Leaves_It_A_Draft(string action)
	{
		var draft = await PostAndReadAsync<JsonElement>(ScopedUrl(), new
		{
			Title = "Incomplete announcement",
			Channels = Array.Empty<string>(),
			ChannelFormats = Array.Empty<AnnouncementChannelFormatDto>()
		});
		var id = draft.GetProperty("id").GetGuid();
		using var response = await Client.PutAsync(ScopedUrl($"/{id}/{action}"), null);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var problem = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		var errors = problem.GetProperty("errors");
		errors.TryGetProperty("description", out _).ShouldBeTrue();
		errors.TryGetProperty("startDate", out _).ShouldBeTrue();
		errors.TryGetProperty("endDate", out _).ShouldBeTrue();
		errors.TryGetProperty("notification_preferences", out _).ShouldBeTrue();
		var stored = await GetAndReadAsync<JsonElement>(ScopedUrl($"/{id}"));
		stored.GetProperty("announcementStatus").GetString().ShouldBe("Draft");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Notification_Options_Read_The_Shared_Saved_Channel_Selection()
	{
		const string settingsUrl = "/api/communication/settings/notification-channels";
		const string legacySettingsUrl = "/api/communication/settings/announcement-channels";
		var optionsUrl = $"{settingsUrl}/options?academicYearId={Factory.SeededAcademicYearId}";
		(await GetAndReadAsync<int[]>(settingsUrl)).ShouldBe([(int)CommunicationChannelType.InApp]);
		(await GetAndReadAsync<CommunicationOptionDto[]>(optionsUrl)).Select(option => option.Label)
			.ShouldBe(["In-App"]);

		using var saved = await Client.PutAsJsonAsync(settingsUrl, new[] { 0, 2, 1, 1 }, JsonOptions);
		saved.EnsureSuccessStatusCode();
		(await GetAndReadAsync<int[]>(settingsUrl)).ShouldBe([1, 0, 2]);
		(await GetAndReadAsync<int[]>(legacySettingsUrl)).ShouldBe([1, 0, 2]);
		(await GetAndReadAsync<CommunicationOptionDto[]>(optionsUrl)).Select(option => option.Label)
			.ShouldBe(["SMS", "WhatsApp", "Email"]);
		(await GetAndReadAsync<CommunicationOptionDto[]>(ScopedUrl("/channel-options")))
			.Select(option => option.Label).ShouldBe(["SMS", "WhatsApp", "Email"]);

		using var unsupported = await Client.PutAsJsonAsync(settingsUrl, new[] { 4 }, JsonOptions);
		unsupported.IsSuccessStatusCode.ShouldBeFalse();
		(await GetAndReadAsync<int[]>(settingsUrl)).ShouldBe([1, 0, 2]);

		using var cleared = await Client.PutAsJsonAsync(settingsUrl, Array.Empty<int>(), JsonOptions);
		cleared.EnsureSuccessStatusCode();
		(await GetAndReadAsync<int[]>(settingsUrl)).ShouldBeEmpty();
		(await GetAndReadAsync<CommunicationOptionDto[]>(optionsUrl)).ShouldBeEmpty();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Save_Draft_Preserves_Publish_And_Due_Time_Without_Sending()
	{
		var publishAt = await StartOfAcademicYearAsync();
		var dueAt = publishAt.AddDays(1);

		var created = await PostAndReadAsync<JsonElement>(ScopedUrl(), new
		{
			Title = "Draft announcement",
			StartDate = publishAt.ToOffset(TimeSpan.FromHours(5.5)),
			EndDate = dueAt.ToOffset(TimeSpan.FromHours(5.5)),
			RequiresAcknowledgement = true
		});

		var stored = await GetAndReadAsync<JsonElement>(ScopedUrl($"/{created.GetProperty("id").GetGuid()}"));
		stored.GetProperty("scheduledAt").GetDateTimeOffset().ShouldBe(publishAt);
		stored.GetProperty("dueAt").GetDateTimeOffset().ShouldBe(dueAt);
		stored.GetProperty("requiresAcknowledgement").GetBoolean().ShouldBeTrue();
		stored.GetProperty("announcementStatus").GetString().ShouldBe("Draft");
		(stored.TryGetProperty("publishedAt", out var publishedAt) ? publishedAt.ValueKind : JsonValueKind.Null)
			.ShouldBe(JsonValueKind.Null);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Auto_Group_Draft_Persists_The_Mode_And_Selected_Roles()
	{
		var created = await PostAndReadAsync<JsonElement>(ScopedUrl(), new
		{
			Title = "Auto group draft",
			AudienceMode = "AutoGroup",
			AutoGroup = new { Roles = new[] { "Parents", "Students" }, StaffType = "All" },
			Channels = Array.Empty<string>()
		});

		var stored = await GetAndReadAsync<JsonElement>(ScopedUrl($"/{created.GetProperty("id").GetGuid()}"));
		var audience = stored.GetProperty("audienceDefinition");
		audience.GetProperty("announcementAudienceMode").GetString().ShouldBe("AutoGroup");
		audience.GetProperty("autoGroup").GetProperty("roles").GetArrayLength().ShouldBe(2);
		stored.GetProperty("channels").GetArrayLength().ShouldBe(0);
	}

	[Theory]
	[InlineData("board", "Select one board")]
	[InlineData("medium", "Select one medium")]
	[InlineData("organization", "Select one organization")]
	[InlineData("class", "Select one class")]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Auto_Group_Rejects_A_Child_Filter_When_Its_Parent_Has_Multiple_Selections(
		string parent, string issue)
	{
		var autoGroup = new
		{
			Roles = new[] { "Students" },
			BoardIds = FilterIds(parent == "board"),
			MediumIds = FilterIds(parent == "medium"),
			OrganizationIds = FilterIds(parent == "organization"),
			ClassIds = FilterIds(parent == "class"),
			DivisionIds = FilterIds(false)
		};

		var preview = await PostAndReadAsync<JsonElement>(ScopedUrl("/audience/preview"), new
		{
			AudienceMode = "AutoGroup",
			AutoGroup = autoGroup,
			Channels = new[] { CommunicationChannelType.InApp }
		});

		preview.GetProperty("totalRecipients").GetInt32().ShouldBe(0);
		preview.GetProperty("canSchedule").GetBoolean().ShouldBeFalse();
		(preview.GetProperty("issues")[0].GetString() ?? string.Empty).ShouldContain(issue);

		using var draft = await Client.PostAsJsonAsync(ScopedUrl(), new
		{
			Title = "Invalid auto group",
			AudienceMode = "AutoGroup",
			AutoGroup = autoGroup
		}, JsonOptions);
		draft.IsSuccessStatusCode.ShouldBeFalse();
	}

	private static Guid[] FilterIds(bool multiple) => multiple ? [Guid.NewGuid(), Guid.NewGuid()] : [Guid.NewGuid()];

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Rejects_Due_Time_At_Or_Before_Publish_Time()
	{
		var publishAt = await StartOfAcademicYearAsync();
		using var response = await Client.PostAsJsonAsync(ScopedUrl(), new
		{
			Title = "Invalid schedule",
			StartDate = publishAt,
			EndDate = publishAt
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var error = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		(error.GetProperty("errors").GetProperty("endDate")[0].GetString() ?? string.Empty)
			.ShouldContain("after publish date and time");
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Rejects_Either_Date_Outside_The_Stored_Academic_Year(bool publish)
	{
		var first = await StartOfAcademicYearAsync();
		var outside = first.AddMinutes(-1);
		using var response = await Client.PostAsJsonAsync(ScopedUrl(), new
		{
			Title = "Outside the year",
			StartDate = publish ? outside : (DateTimeOffset?)null,
			EndDate = publish ? null : (DateTimeOffset?)outside
		}, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var error = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		(error.GetProperty("errors").GetProperty(publish ? "startDate" : "endDate")[0].GetString() ?? string.Empty)
			.ShouldContain("within the academic year");
	}

	private async Task<DateTimeOffset> StartOfAcademicYearAsync()
	{
		var year = await GetAndReadAsync<JsonElement>($"/api/app/academic-year/{Factory.SeededAcademicYearId}");
		var firstDay = DateOnly.ParseExact(year.GetProperty("startDate").GetString()![..10], "yyyy-MM-dd");
		return new DateTimeOffset(firstDay.ToDateTime(TimeOnly.MinValue), TimeSpan.FromMinutes(330));
	}

	[Theory]
	[InlineData(CommunicationChannelType.InApp, null, "Classes resume on Monday", "Classes resume on Monday", false)]
	[InlineData(CommunicationChannelType.InApp, "Hello {{recipient_name}}\n{{message}}", "Bring your sports kit", "Hello Aarav Shah", false)]
	[InlineData(CommunicationChannelType.Email, "{{title}}\n{{message}}", "Visit the school office", "Open house", false)]
	[InlineData(CommunicationChannelType.Email, "By {{due_at}}\n{{message}}", "Return the consent form", "17/12/2026 16:30", false)]
	[InlineData(CommunicationChannelType.Email, "{{message}}\n{{action_link}}", "Review the timetable", "https://example.test/school", false)]
	[InlineData(CommunicationChannelType.Email, "{{unknown}}\n{{message}}", "Science fair submissions", "Unknown field", true)]
	[InlineData(CommunicationChannelType.InApp, "{{due_at\n{{message}}", "Library reminder", "A field is incomplete", true)]
	[InlineData(CommunicationChannelType.Sms, "{{message}}", "Parent meeting at 10 AM", "Parent meeting at 10 AM", false)]
	[InlineData(CommunicationChannelType.Sms, "{{message}}{{message}}{{message}}", "REPEAT_LONG", "aaaa", false)]
	[InlineData(CommunicationChannelType.WhatsApp, null, "Basketball trials on Friday", "Basketball trials on Friday", false)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Preview_Renders_Announcement_Examples(CommunicationChannelType channel,
		string? format, string message, string expected, bool hasError)
	{
		var results = await PostAndReadAsync<JsonElement>(ScopedUrl("/formats/preview"), new
		{
			Title = "Open house",
			Message = message == "REPEAT_LONG" ? new string('a', 310) : $"<p>{message}</p>",
			LinkUrl = "https://example.test/school",
			EndDate = new DateTimeOffset(2026, 12, 17, 16, 30, 0, TimeSpan.FromMinutes(330)),
			Channels = new[] { channel },
			ChannelFormats = format == null ? Array.Empty<AnnouncementChannelFormatDto>() :
				new[] { new AnnouncementChannelFormatDto { Channel = channel, Body = format } }
		});

		var result = results[0];
		var errors = result.GetProperty("errors");
		if (hasError)
			errors.GetRawText().ShouldContain(expected);
		else
		{
			errors.GetArrayLength().ShouldBe(0);
			(result.GetProperty("body").GetString() ?? string.Empty).ShouldContain(expected);
		}
		if (message == "REPEAT_LONG") result.GetProperty("smsSegments").GetInt32().ShouldBe(7);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Draft_Retains_Its_Formats_In_The_Announcement_Response()
	{
		const string inAppBody = "{{message}}\n{{action_link}}{{document_link}}";
		var created = await PostAndReadAsync<JsonElement>(ScopedUrl(), new
		{
			Title = "Customized draft",
			Message = "<p>Read the announcement.</p>",
			Channels = new[] { "In-App", "Email" },
			ChannelFormats = new[]
			{
				new { Channel = CommunicationChannelType.InApp, Body = inAppBody }
			}
		});
		var stored = await GetAndReadAsync<JsonElement>(ScopedUrl($"/{created.GetProperty("id").GetGuid()}"));
		stored.GetProperty("channelFormats")[0].GetProperty("body").GetString().ShouldBe(inAppBody);
		stored.GetProperty("announcementStatus").GetString().ShouldBe("Draft");
	}
}
