using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.HR.Calendar.Events;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Xunit;

namespace ShikshaMitra.HR.Calendar;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class EventApi_Tests : ShikshaMitraApiTestBase
{
	private const string BaseUrl = "/api/calendar/events";

	public EventApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	#region Tier 0 — Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Create_Event()
	{
		var eventType = await CalendarTestHelper.CreateEventTypeAsync(Client, "EvtCreate");
		var academicYearId = Factory.SeededAcademicYearId;

		var input = new CreateUpdateEventDto
		{
			AcademicYearId = academicYearId,
			Title = TestDataHelper.UniqueName("AnnualDay"),
			EventTypeId = eventType.Id,
			Mode = EventMode.Offline,
			Venue = "School Auditorium",
			StartDate = DateTimeOffset.UtcNow,
			EndDate = DateTimeOffset.UtcNow.AddHours(1),
			StartTime = "09:00",
			EndTime = "17:00",
			IsRecurring = false,
			AudienceIds = new List<Guid>(),
		};

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={academicYearId}", input, JsonOptions);

		response.EnsureSuccessStatusCode();
		var body = await response.Content.ReadFromJsonAsync<EventDto>(JsonOptions);
		body.ShouldNotBeNull();
		body.Id.ShouldNotBe(Guid.Empty);
		body.StartDate.ShouldNotBeNull();
		body.EndDate.ShouldNotBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Archived_type_is_excluded_from_new_events_and_stays_in_use_after_event_deletion()
	{
		await CalendarTestHelper.CreateEventTypeAsync(Client, "ExistingType");
		var type = await CalendarTestHelper.CreateEventTypeAsync(Client, "ArchivedAfterUse");
		var academicYearId = Factory.SeededAcademicYearId;
		var input = new CreateUpdateEventDto
		{
			AcademicYearId = academicYearId,
			Title = TestDataHelper.UniqueName("ArchivedTypeEvent"),
			EventTypeId = type.Id,
			Mode = EventMode.Offline,
			Venue = "School Auditorium",
			StartDate = DateTimeOffset.UtcNow,
			EndDate = DateTimeOffset.UtcNow.AddHours(1),
			StartTime = "09:00",
			EndTime = "17:00",
			AudienceIds = new List<Guid>(),
		};
		using var created = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={academicYearId}", input, JsonOptions);
		created.EnsureSuccessStatusCode();
		var row = await created.Content.ReadFromJsonAsync<EventDto>(JsonOptions);
		row.ShouldNotBeNull();

		using var archived = await Client.PostAsJsonAsync($"/api/communication/settings/event-types/{type.Id}/archive", new { });
		archived.EnsureSuccessStatusCode();
		using var options = await Client.GetAsync($"/api/calendar/event-types?activeOnly=true&search={Uri.EscapeDataString(type.Name)}");
		options.EnsureSuccessStatusCode();
		var types = await options.Content.ReadFromJsonAsync<PagedResultDto<EventTypeDto>>(JsonOptions);
		types.ShouldNotBeNull();
		types.Items.ShouldBeEmpty();

		using var rejected = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={academicYearId}", input, JsonOptions);
		await rejected.ShouldRejectAsync(CommunicationSettingRules.Archived, HttpStatusCode.Conflict);
		using var updated = await Client.PutAsJsonAsync($"{BaseUrl}/{row.Id}", input, JsonOptions);
		updated.EnsureSuccessStatusCode();
		using var eventDeleted = await Client.DeleteAsync($"{BaseUrl}/{row.Id}");
		eventDeleted.EnsureSuccessStatusCode();
		using var typeDeleted = await Client.DeleteAsync($"/api/calendar/event-types/{type.Id}");
		await typeDeleted.ShouldRejectAsync(CommunicationSettingRules.InUse, HttpStatusCode.Conflict);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Create_Meeting_Event_With_Meeting_Date_Only()
	{
		var eventType = await CalendarTestHelper.GetOrCreateMeetingEventTypeAsync(Client);
		var academicYearId = Factory.SeededAcademicYearId;
		var meetingDate = DateTimeOffset.UtcNow.AddDays(3);

		var input = new CreateUpdateEventDto
		{
			AcademicYearId = academicYearId,
			Title = TestDataHelper.UniqueName("MeetingEvt"),
			EventTypeId = eventType.Id,
			Mode = EventMode.Online,
			Venue = "https://school.example/room",
			MeetingDate = meetingDate,
			StartTime = "09:00",
			EndTime = "10:00",
			IsRecurring = false,
			AudienceIds = new List<Guid>(),
		};

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={academicYearId}", input, JsonOptions);

		response.EnsureSuccessStatusCode();
		var body = await response.Content.ReadFromJsonAsync<EventDto>(JsonOptions);
		body.ShouldNotBeNull();
		body.Venue.ShouldBe(input.Venue);
		var saved = await Client.GetFromJsonAsync<EventDto>($"{BaseUrl}/{body.Id}", JsonOptions);
		saved.ShouldNotBeNull();
		saved.Venue.ShouldBe(input.Venue);
		body.MeetingDate.ShouldNotBeNull();
		body.MeetingDate!.Value.Date.ShouldBe(meetingDate.Date);
		body.StartDate.ShouldNotBeNull();
		body.EndDate.ShouldNotBeNull();
		body.StartDate!.Value.Date.ShouldBe(meetingDate.Date);
		body.EndDate!.Value.Date.ShouldBe(meetingDate.Date);
	}

	[Theory]
	[InlineData(false, 0)]
	[InlineData(false, -1)]
	[InlineData(true, 0)]
	[InlineData(true, -1)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Nonpositive_Event_And_Meeting_Durations(bool meeting, int hours)
	{
		var eventType = meeting
			? await CalendarTestHelper.GetOrCreateMeetingEventTypeAsync(Client)
			: await CalendarTestHelper.CreateEventTypeAsync(Client, "Duration");
		var start = new DateTimeOffset(2026, 12, 25, 13, 0, 0, TimeSpan.Zero);
		var input = new CreateUpdateEventDto
		{
			AcademicYearId = Factory.SeededAcademicYearId, Title = TestDataHelper.UniqueName("Duration"),
			EventTypeId = eventType.Id, Mode = EventMode.Offline, Venue = "Hall",
			MeetingDate = meeting ? start : null, StartDate = meeting ? null : start,
			EndDate = meeting ? null : start.AddHours(hours),
			StartTime = "13:00", EndTime = hours == 0 ? "13:00" : "12:00"
		};
		using var response = await Client.PostAsJsonAsync($"{BaseUrl}?academicYearId={input.AcademicYearId}", input, JsonOptions);
		await response.ShouldRejectFieldsAsync(meeting ? "endTime" : "endDate");
	}

	[Theory]
	[InlineData(null)]
	[InlineData("javascript:alert(1)")]
	[InlineData("https://user:secret@school.example/join")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Invalid_Online_Link_On_Update(string? link)
	{
		var created = await CreateEventAsync("Room");
		var input = new CreateUpdateEventDto
		{
			AcademicYearId = created.AcademicYearId, Title = created.Title,
			EventTypeId = created.EventTypeId, Mode = EventMode.Online, Venue = link,
			StartDate = created.StartDate, EndDate = created.EndDate, StartTime = "09:00", EndTime = "10:00"
		};
		using var response = await Client.PutAsJsonAsync($"{BaseUrl}/{created.Id}", input, JsonOptions);
		await response.ShouldRejectFieldsAsync("venue");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Non_Meeting_Event_Without_Date_Range()
	{
		var eventType = await CalendarTestHelper.CreateEventTypeAsync(Client, "NoRangeEvt");
		var academicYearId = Factory.SeededAcademicYearId;

		var input = new CreateUpdateEventDto
		{
			AcademicYearId = academicYearId,
			Title = TestDataHelper.UniqueName("NoRangeEvt"),
			EventTypeId = eventType.Id,
			Mode = EventMode.Online,
			Venue = "https://school.example/room",
			StartTime = "09:00",
			EndTime = "10:00",
			IsRecurring = false,
			AudienceIds = new List<Guid>(),
		};

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={academicYearId}", input, JsonOptions);

		await response.ShouldRejectAsync(HRErrorCodes.EventDateRangeRequired);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Non_Meeting_Event_With_EndDate_Before_StartDate()
	{
		var eventType = await CalendarTestHelper.CreateEventTypeAsync(Client, "BadRangeEvt");
		var academicYearId = Factory.SeededAcademicYearId;

		var input = new CreateUpdateEventDto
		{
			AcademicYearId = academicYearId,
			Title = TestDataHelper.UniqueName("BadRangeEvt"),
			EventTypeId = eventType.Id,
			Mode = EventMode.Online,
			Venue = "https://school.example/room",
			StartDate = DateTimeOffset.UtcNow.AddDays(5),
			EndDate = DateTimeOffset.UtcNow.AddDays(3),
			StartTime = "09:00",
			EndTime = "10:00",
			IsRecurring = false,
			AudienceIds = new List<Guid>(),
		};

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={academicYearId}", input, JsonOptions);

		await response.ShouldRejectFieldsAsync("endDate");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Event_By_Id()
	{
		var created = await CreateEventAsync("GetEvt");

		var response = await Client.GetAsync($"{BaseUrl}/{created.Id}");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<EventDto>(JsonOptions);
		body.ShouldNotBeNull();
		body.Id.ShouldBe(created.Id);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Event_List()
	{
		await CreateEventAsync("ListEvt");

		var response = await Client.GetAsync($"{BaseUrl}?SkipCount=0&MaxResultCount=10");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PagedResultDto<EventDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Items.ShouldNotBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Update_Event()
	{
		var created = await CreateEventAsync("UpdEvt");

		var updateDto = new CreateUpdateEventDto
		{
			AcademicYearId = created.AcademicYearId,
			Title = TestDataHelper.UniqueName("UpdatedEvt"),
			EventTypeId = created.EventTypeId,
			Mode = EventMode.Online,
			Venue = "https://school.example/room",
			StartDate = DateTimeOffset.UtcNow.AddDays(2),
			EndDate = DateTimeOffset.UtcNow.AddDays(2).AddHours(2),
			StartTime = "10:00",
			EndTime = "12:00",
			IsRecurring = false,
			AudienceIds = new List<Guid>(),
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{created.Id}", updateDto, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	#endregion

	#region Tier 1 — Important

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Delete_Event()
	{
		var created = await CreateEventAsync("DelEvt");

		var response = await Client.DeleteAsync($"{BaseUrl}/{created.Id}");

		response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Events_By_Type()
	{
		var created = await CreateEventAsync("ByTypeEvt");

		var response = await Client.GetAsync(
			$"{BaseUrl}/by-type/{created.EventTypeId}?SkipCount=0&MaxResultCount=10");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PagedResultDto<EventDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Items.Any(x => x.Id == created.Id).ShouldBeTrue();
		body.Items.All(x => x.EventTypeId == created.EventTypeId).ShouldBeTrue();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Events_By_Status()
	{
		var active = await CreateEventAsync("ByStatusEvt");

		var response = await Client.GetAsync($"{BaseUrl}/by-status/1?SkipCount=0&MaxResultCount=50");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PagedResultDto<EventDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Items.Any(x => x.Id == active.Id).ShouldBeTrue();
		body.Items.All(x => x.Status == 1).ShouldBeTrue();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Clear_Stale_Event_Details_On_Update()
	{
		var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
		var poster = await CalendarTestHelper.UploadPosterAsync(Client, bytes);
		var created = await CreateEventAsync("ClearEvt", poster: poster);
		created.Poster.ShouldBe(poster);
		var updateDto = new CreateUpdateEventDto
		{
			AcademicYearId = created.AcademicYearId,
			Title = TestDataHelper.UniqueName("ClearedEvt"),
			EventTypeId = created.EventTypeId,
			Description = string.Empty,
			Poster = string.Empty,
			Mode = EventMode.Online,
			Venue = "https://school.example/room",
			StartDate = created.StartDate,
			EndDate = created.EndDate,
			StartTime = "10:00",
			EndTime = "12:00",
			IsRecurring = false,
			RecurrenceJson = null,
			AudienceIds = new List<Guid>(),
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{created.Id}", updateDto, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<EventDto>(JsonOptions);
		body.ShouldNotBeNull();
		body.Mode.ShouldBe(EventMode.Online);
		body.Venue.ShouldBe("https://school.example/room");
		body.Description.ShouldBe(string.Empty);
		body.Poster.ShouldBe(string.Empty);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Filter_Event_List_By_Status()
	{
		var active = await CreateEventAsync("ActiveStatusEvt");

		var response = await Client.GetAsync(
			$"{BaseUrl}?AcademicYearId={Factory.SeededAcademicYearId}&Status=1&SkipCount=0&MaxResultCount=50");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PagedResultDto<EventDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Items.Any(x => x.Id == active.Id).ShouldBeTrue();
		body.Items.All(x => x.Status == 1).ShouldBeTrue();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_404_For_Nonexistent()
	{
		var response = await Client.GetAsync($"{BaseUrl}/{Guid.NewGuid()}");

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	#endregion

	#region Helpers

	private async Task<EventDto> CreateEventAsync(string suffix, DateTimeOffset? meetingDate = null, string? poster = null)
	{
		var eventType = await CalendarTestHelper.CreateEventTypeAsync(Client, suffix);
		var academicYearId = Factory.SeededAcademicYearId;

		var input = new CreateUpdateEventDto
		{
			AcademicYearId = academicYearId,
			Title = TestDataHelper.UniqueName(suffix),
			EventTypeId = eventType.Id,
			Mode = EventMode.Offline,
			Venue = "Test Venue",
			StartDate = meetingDate ?? DateTimeOffset.UtcNow,
			EndDate = meetingDate ?? DateTimeOffset.UtcNow.AddHours(1),
			StartTime = "09:00",
			EndTime = "17:00",
			Description = "Original description",
			Poster = poster,
			MeetingDate = meetingDate,
			IsRecurring = false,
			AudienceIds = new List<Guid>(),
		};

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}?academicYearId={academicYearId}", input, JsonOptions);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<EventDto>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create event");
	}

	#endregion
}
