using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.Infrastructure.Data;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HR.Calendar;

internal sealed class CalendarEventCleanup(HttpClient client, Guid eventId) : IAsyncDisposable
{
	public async ValueTask DisposeAsync()
	{
		using var response = await client.DeleteAsync($"/api/calendar/events/{eventId}");
		response.EnsureSuccessStatusCode();
	}
}

public static class CalendarTestHelper
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	public static async Task<string> UploadPosterAsync(HttpClient client, byte[] bytes)
	{
		using var upload = new MultipartFormDataContent();
		upload.Add(new ByteArrayContent(bytes), "file", "poster.png");
		using var response = await client.PostAsync("/api/files", upload);
		response.EnsureSuccessStatusCode();
		var name = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetString();
		return $"/api/files/{name}";
	}

	public static string UniqueTypeName(string prefix) => TestDataHelper.UniqueName(prefix).Replace('_', ' ');

	public static async Task<EventTypeDto> CreateEventTypeAsync(
		HttpClient client, string? nameSuffix = null)
	{
		var input = new CreateUpdateEventTypeDto
		{
			Name = UniqueTypeName(nameSuffix ?? "EvtType"),
			Color = "#FF5733",
			Description = "Test event type",
		};

		var response = await client.PostAsJsonAsync("/api/calendar/event-types", input, JsonOptions);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<EventTypeDto>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create event type");
	}

	public static async Task<EventTypeDto> GetOrCreateMeetingEventTypeAsync(HttpClient client)
	{
		var response = await client.GetAsync("/api/calendar/event-types?SkipCount=0&MaxResultCount=100");
		response.EnsureSuccessStatusCode();

		var page = await response.Content.ReadFromJsonAsync<PagedResultDto<EventTypeDto>>(JsonOptions);
		var existing = page?.Items.FirstOrDefault(x => x.Name == EventTypeNames.MeetingEvent);
		if (existing is not null)
		{
			return existing;
		}

		var input = new CreateUpdateEventTypeDto
		{
			Name = EventTypeNames.MeetingEvent,
			Color = "#3366FF",
			Description = "Meeting event type",
		};

		var createResponse = await client.PostAsJsonAsync("/api/calendar/event-types", input, JsonOptions);
		createResponse.EnsureSuccessStatusCode();
		return await createResponse.Content.ReadFromJsonAsync<EventTypeDto>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create meeting event type");
	}

	public static async Task<HolidayTypeDto> CreateHolidayTypeAsync(
		HttpClient client, string? nameSuffix = null)
	{
		var input = new CreateUpdateHolidayTypeDto
		{
			Name = UniqueTypeName(nameSuffix ?? "HolType"),
			Color = "#00BFFF",
			Description = "Test holiday type",
		};

		var response = await client.PostAsJsonAsync("/api/calendar/holiday-types", input, JsonOptions);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<HolidayTypeDto>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create holiday type");
	}
}
