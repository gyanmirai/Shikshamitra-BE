using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Application.Contracts.HR.Calendar.CalendarView;
using ShikshaMitra.Application.Contracts.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Calendar;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class CalendarScheduleApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private string Url => $"/api/calendar/events?academicYearId={Factory.SeededAcademicYearId}";

	private async Task<CreateUpdateEventDto> MeetingAsync() => new()
	{
		AcademicYearId = Factory.SeededAcademicYearId,
		Title = TestDataHelper.UniqueName("Schedule"),
		EventTypeId = (await CalendarTestHelper.GetOrCreateMeetingEventTypeAsync(Client)).Id,
		MeetingDate = DateTimeOffset.Parse("2026-12-23T00:00:00Z"),
		StartTime = "9:00", EndTime = "10:00", Mode = EventMode.Online,
		Venue = "https://example.test/meeting?room=a"
	};

	[Theory]
	[InlineData("09:00")]
	[InlineData("08:59")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Rejects_non_positive_meeting_and_ordinary_ranges(string end)
	{
		var input = await MeetingAsync();
		input.EndTime = end;
		using var meeting = await Client.PostAsJsonAsync(Url, input, JsonOptions);
		await meeting.ShouldRejectFieldsAsync("endTime");

		input.EventTypeId = (await CalendarTestHelper.CreateEventTypeAsync(Client, "TimeRange")).Id;
		input.StartDate = input.MeetingDate!.Value.AddHours(9);
		input.EndDate = input.MeetingDate.Value.Add(TimeSpan.Parse(end));
		input.MeetingDate = null;
		using var ordinary = await Client.PostAsJsonAsync(Url, input, JsonOptions);
		await ordinary.ShouldRejectFieldsAsync("endDate");
		input.EndDate = input.EndDate.Value.AddDays(1);
		using var overnight = await Client.PostAsJsonAsync(Url, input, JsonOptions);
		overnight.EnsureSuccessStatusCode();
		var saved = (await overnight.Content.ReadFromJsonAsync<EventDto>(JsonOptions)).ShouldNotBeNull();
		await using var cleanup = new CalendarEventCleanup(Client, saved.Id);
		saved.EndDate.ShouldBe(input.EndDate);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Rejects_invalid_poster_content_and_untrusted_references_on_update()
	{
		var input = await MeetingAsync();
		using var response = await Client.PostAsJsonAsync(Url, input, JsonOptions);
		response.EnsureSuccessStatusCode();
		var created = (await response.Content.ReadFromJsonAsync<EventDto>(JsonOptions)).ShouldNotBeNull();
		await using var cleanup = new CalendarEventCleanup(Client, created.Id);
		var path = $"/api/calendar/events/{created.Id}";
		foreach (var poster in new[] { "poster.png", "https://example.test/poster.png", "/api/files/../file", await CalendarTestHelper.UploadPosterAsync(Client, [1, 2, 3]) })
		{
			input.Poster = poster;
			using var rejected = await Client.PutAsJsonAsync(path, input, JsonOptions);
			((int)rejected.StatusCode).ShouldBeInRange(400, 499);
		}
		(await Client.GetFromJsonAsync<EventDto>(path, JsonOptions))!.Poster.ShouldBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Keeps_a_series_editable_after_the_first_meeting_and_filters_by_occurrence()
	{
		var input = await MeetingAsync();
		var today = DateTimeOffset.UtcNow.Date;
		input.MeetingDate = new DateTimeOffset(today.AddDays(-1), TimeSpan.FromMinutes(330));
		input.IsRecurring = true;
		input.RecurrenceJson = JsonSerializer.Serialize(new { repeatFrequency = "Daily", repeatUntil = today.AddDays(1).ToString("yyyy-MM-dd") });
		using var saved = await Client.PostAsJsonAsync(Url, input, JsonOptions);
		saved.EnsureSuccessStatusCode();
		var created = (await saved.Content.ReadFromJsonAsync<EventDto>(JsonOptions)).ShouldNotBeNull();
		await using var cleanup = new CalendarEventCleanup(Client, created.Id);
		created.Status.ShouldBe((int)EventStatus.Active);
		created.MeetingDate!.Value.Date.ShouldBe(today.AddDays(-1));

		var filter = $"&search={Uri.EscapeDataString(input.Title)}";
		var list = await Client.GetFromJsonAsync<PagedResultDto<EventDto>>(
			$"{Url}{filter}&fromDate={today:yyyy-MM-dd}&status=1", JsonOptions);
		list!.Items.Single().Id.ShouldBe(created.Id);
		var view = $"/api/calendar/view?academicYearId={input.AcademicYearId}{filter}&status=0&visibleStart={today:yyyy-MM-dd}T00:00:00Z&visibleEnd={today.AddDays(2):yyyy-MM-dd}T00:00:00Z";
		var future = await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(view, JsonOptions);
		future!.TotalCount.ShouldBe(1);
		future.Items.Single().StartDate.Date.ShouldBe(today.AddDays(1));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Legacy_calendar_and_filtered_list_agree_on_the_last_school_day_and_unreadable_rules()
	{
		var input = await MeetingAsync();
		using var response = await Client.PostAsJsonAsync(Url, input, JsonOptions);
		response.EnsureSuccessStatusCode();
		var created = (await response.Content.ReadFromJsonAsync<EventDto>(JsonOptions)).ShouldNotBeNull();
		await using var cleanup = new CalendarEventCleanup(Client, created.Id);
		var filter = $"&search={Uri.EscapeDataString(input.Title)}";
		var view = $"/api/calendar/view?academicYearId={input.AcademicYearId}{filter}&visibleStart=2026-12-01T00:00:00Z&visibleEnd=2027-01-01T00:00:00Z";

		async Task SetStoredRule(string json)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var events = services.GetRequiredService<IEventRepository>();
			var item = await events.GetAsync(created.Id);
			item.IsRecurring = true;
			item.Poster = "legacy.png";
			item.RecurrenceJson = json;
			await events.UpdateAsync(item);
			await unit.CompleteAsync();
		}

		// The old date picker serialized midnight in India as the previous evening in UTC.
		await SetStoredRule("""{"repeatFrequency":"Weekly","customDays":["Wednesday"],"repeatUntil":"2026-12-29T18:30:00.000Z"}""");
		var page = await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(view, JsonOptions);
		page!.Items.Select(i => i.StartDate.Day).ShouldBe(new[] { 23, 30 });
		var list = await Client.GetFromJsonAsync<PagedResultDto<EventDto>>(
			$"{Url}{filter}&fromDate=2026-12-30&toDate=2026-12-30", JsonOptions);
		list!.Items.Single().Id.ShouldBe(created.Id);

		await SetStoredRule("{");
		var fallback = await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(view, JsonOptions);
		fallback!.Items.Single().StartDate.Day.ShouldBe(23);
		var filtered = await Client.GetFromJsonAsync<PagedResultDto<EventDto>>(
			$"{Url}{filter}&fromDate=2026-12-23&toDate=2026-12-23", JsonOptions);
		filtered!.Items.Single().Id.ShouldBe(created.Id);
		input.Poster = "legacy.png";
		using var unchanged = await Client.PutAsJsonAsync($"/api/calendar/events/{created.Id}", input, JsonOptions);
		unchanged.EnsureSuccessStatusCode();
		input.Poster = "replacement.png";
		using var rejected = await Client.PutAsJsonAsync($"/api/calendar/events/{created.Id}", input, JsonOptions);
		await rejected.ShouldRejectAsync(HRErrorCodes.EventPosterInvalid);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Round_trips_online_series_poster_and_paged_occurrences()
	{
		var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
		var input = await MeetingAsync();
		input.Poster = await CalendarTestHelper.UploadPosterAsync(Client, bytes);
		input.IsRecurring = true;
		input.RecurrenceJson = """{"repeatFrequency":"Weekly","customDays":["Wednesday","Friday"],"repeatUntil":"2026-12-30"}""";
		using var saved = await Client.PostAsJsonAsync(Url, input, JsonOptions);
		saved.EnsureSuccessStatusCode();
		var created = (await saved.Content.ReadFromJsonAsync<EventDto>(JsonOptions)).ShouldNotBeNull();
		await using var cleanup = new CalendarEventCleanup(Client, created.Id);
		var path = $"/api/calendar/events/{created.Id}";
		var reopened = await Client.GetFromJsonAsync<EventDto>(path, JsonOptions);
		reopened!.Venue.ShouldBe(input.Venue);
		reopened.RecurrenceJson.ShouldBe(input.RecurrenceJson);
		reopened.Poster.ShouldBe(input.Poster);
		(await Client.GetByteArrayAsync(reopened.Poster)).ShouldBe(bytes);
		var detail = await Client.GetFromJsonAsync<CalendarItemDetailsDto>($"/api/calendar/items/{created.Id}", JsonOptions);
		detail!.Venue!.MeetingLink.ShouldBe(input.Venue);

		var view = $"/api/calendar/view?academicYearId={input.AcademicYearId}&search={Uri.EscapeDataString(input.Title)}&visibleStart=2026-12-01T00:00:00Z&visibleEnd=2027-01-01T00:00:00Z";
		var page = await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(view + "&skipCount=1&maxResultCount=2", JsonOptions);
		page!.TotalCount.ShouldBe(3);
		page.Items.Select(i => i.StartDate.Day).ShouldBe(new[] { 25, 30 });
		page.Items.All(i => i.Id == created.Id).ShouldBeTrue();

		input.Venue = "https://example.test/updated";
		input.RecurrenceJson = """{"repeatFrequency":"Custom","customInterval":"months","customIntervalCount":2,"monthlyOption":"onThe","onTheWeek":"Last","onTheDay":"Friday","repeatUntil":"2027-03-31"}""";
		using var updated = await Client.PutAsJsonAsync(path, input, JsonOptions);
		updated.EnsureSuccessStatusCode();
		var edited = await Client.GetFromJsonAsync<EventDto>(path, JsonOptions);
		edited!.Venue.ShouldBe(input.Venue);
		edited.Poster.ShouldBe(input.Poster);
		edited.RecurrenceJson.ShouldBe(input.RecurrenceJson);
		var changed = await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(view, JsonOptions);
		changed!.Items.Select(i => i.StartDate.ToString("yyyy-MM-dd")).ShouldBe(new[] { "2026-12-23", "2026-12-25" });

		input.Poster = null;
		input.IsRecurring = false;
		input.RecurrenceJson = null;
		using var cleared = await Client.PutAsJsonAsync(path, input, JsonOptions);
		cleared.EnsureSuccessStatusCode();
		(await cleared.Content.ReadFromJsonAsync<EventDto>(JsonOptions))!.Poster.ShouldBeNull();
		(await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(view, JsonOptions))!.TotalCount.ShouldBe(1);
	}
}
