using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Communication)]
public class AnnouncementLifecycleApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private string ScopedUrl(string suffix = "") => $"/api/announcements{suffix}?academicYearId={Factory.SeededAcademicYearId}";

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
		var created = await PostAndReadAsync<JsonElement>(ScopedUrl(), new
		{
			Title = "Customized draft",
			Channels = new[] { "In-App" },
			ChannelFormats = new[]
			{
				new { Channel = CommunicationChannelType.InApp, Body = "Hello {{recipient_name}}\n{{message}}" }
			}
		});
		var stored = await GetAndReadAsync<JsonElement>(ScopedUrl($"/{created.GetProperty("id").GetGuid()}"));
		stored.GetProperty("channelFormats")[0].GetProperty("body").GetString()
			.ShouldBe("Hello {{recipient_name}}\n{{message}}");
		stored.GetProperty("announcementStatus").GetString().ShouldBe("Draft");
	}
}
