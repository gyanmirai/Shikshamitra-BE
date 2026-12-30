using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.HR.Calendar.CalendarView;
using ShikshaMitra.Application.Contracts.HR.Calendar.Events;
using ShikshaMitra.Application.Contracts.HR.Calendar.Holidays;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Volo.Abp.SettingManagement;
using ShikshaMitra.Settings;
using ShikshaMitra.HR.Calendar.Holidays;
using Xunit;

namespace ShikshaMitra.HR.Calendar;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class CalendarViewApi_Tests : ShikshaMitraApiTestBase, IClassFixture<IsolatedHrCalendarTestFactory>
{
	private const string BaseUrl = "/api/calendar";

	public CalendarViewApi_Tests(IsolatedHrCalendarTestFactory factory) : base(factory) { }

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Holiday_filter_list_and_details_use_the_school_day_across_the_date_line()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		using var current = services.GetRequiredService<ICurrentTenant>().Change(school);
		var settings = services.GetRequiredService<ISettingManager>();
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		async Task SetZone(string zone)
		{
			using var unit = units.Begin(requiresNew: true);
			await settings.SetForTenantAsync(school, ShikshaMitraSettingDefinitionProvider.HrReportingTimeZone, zone, forceToSet: true);
			await unit.CompleteAsync();
		}

		var west = DateTime.UtcNow.Hour == 11 ? "Etc/GMT+11" : "Etc/GMT+12";
		const string east = "Pacific/Kiritimati";
		var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(west)));
		var holiday = await CreateHolidayAsync("CalendarDateLine", day.AddDays(-1), day);
		async Task AssertStatus(HolidayStatus expected)
		{
			var url = $"{BaseUrl}/view?academicYearId={Factory.SeededAcademicYearId}&search=CalendarDateLine&Statuses={(int)expected}";
			var list = await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(url, JsonOptions);
			list.ShouldNotBeNull().Items.Single(x => x.Id == holiday.Id).Status.ShouldBe((int)expected);
			var detail = await Client.GetFromJsonAsync<CalendarItemDetailsDto>($"{BaseUrl}/items/{holiday.Id}", JsonOptions);
			detail.ShouldNotBeNull().Status.ShouldBe((int)expected);
		}
		try
		{
			await SetZone(west);
			await AssertStatus(HolidayStatus.Ongoing);
			await SetZone(east);
			await AssertStatus(HolidayStatus.Completed);
		}
		finally { await SetZone(ShikshaMitraSettingDefinitionProvider.DefaultHrReportingTimeZone); }
	}

	#region Tier 0 - Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Calendar_View()
	{
		var academicYearId = Guid.NewGuid();

		var response = await Client.GetAsync(
			$"{BaseUrl}/view?academicYearId={academicYearId}&page=1&pageSize=10");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	#endregion

	#region Tier 1 - Important

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Place_Event_On_Persisted_Date_Range()
	{
		var academicYearId = Factory.SeededAcademicYearId;
		var startDate = DateTimeOffset.UtcNow.AddDays(9);
		var endDate = DateTimeOffset.UtcNow.AddDays(10);
		var created = await CreateEventAsync("CalViewDateRange", startDate, endDate);

		var response = await Client.GetAsync(
			$"{BaseUrl}/view?academicYearId={academicYearId}&SkipCount=0&MaxResultCount=100");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(JsonOptions);
		body.ShouldNotBeNull();
		var item = body.Items.Single(x => x.Id == created.Id);
		item.StartDate.Date.ShouldBe(startDate.Date);
		item.EndDate.Date.ShouldBe(endDate.Date);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Distinguish_Range_Instants_From_Meeting_Days_And_Clocks()
	{
		var year = Factory.SeededAcademicYearId;
		var marker = $"CalClock{Guid.NewGuid():N}";
		var start = new DateTimeOffset(2026, 12, 22, 23, 30, 0, TimeSpan.Zero);
		var range = await CreateEventAsync(marker, start, start.AddHours(1));
		var type = await CalendarTestHelper.GetOrCreateMeetingEventTypeAsync(Client);
		using var created = await Client.PostAsJsonAsync($"{BaseUrl}/events?academicYearId={year}", new
		{
			academicYearId = year, eventTypeId = type.Id, title = marker + "Meeting",
			meetingDate = "2026-12-23", startTime = "9:00", endTime = "10:00",
			isRecurring = true, recurrenceJson = """{"repeatFrequency":"Weekly","customDays":["Wednesday"],"repeatUntil":"2027-01-23"}"""
		}, JsonOptions);
		created.EnsureSuccessStatusCode();
		var meeting = (await created.Content.ReadFromJsonAsync<EventDto>(JsonOptions)).ShouldNotBeNull();

		var result = await Client.GetFromJsonAsync<JsonElement>($"{BaseUrl}/view?academicYearId={year}&search={marker}", JsonOptions);
		var items = result.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetGuid());
		items.Count.ShouldBe(2);
		items[meeting.Id].GetProperty("isRecurring").GetBoolean().ShouldBeTrue();
		items[meeting.Id].GetProperty("recurrenceJson").GetString().ShouldBe(meeting.RecurrenceJson);
		items[range.Id].GetProperty("startDate").GetDateTimeOffset().ShouldBe(start);
		items[range.Id].GetProperty("endDate").GetDateTimeOffset().ShouldBe(start.AddHours(1));
		items[meeting.Id].GetProperty("startDate").GetString()!.ShouldStartWith("2026-12-23");
		items[meeting.Id].GetProperty("startTime").GetString().ShouldBe("9:00");
		items[meeting.Id].GetProperty("endTime").GetString().ShouldBe("10:00");
		items[range.Id].GetProperty("isMeeting").GetBoolean().ShouldBeFalse();
		items[meeting.Id].GetProperty("isMeeting").GetBoolean().ShouldBeTrue();

		// In a western time zone the event is on the 22nd. The meeting stays on the 23rd.
		var western = await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(
			$"{BaseUrl}/view?academicYearId={year}&search={marker}" +
			"&visibleStart=2026-12-23T00:00:00-08:00&visibleEnd=2026-12-24T00:00:00-08:00", JsonOptions);
		western.ShouldNotBeNull().Items.Single().Id.ShouldBe(meeting.Id);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Page_Visible_Meeting_Occurrences()
	{
		var marker = $"Series{Guid.NewGuid():N}";
		var series = await CreateSeriesAsync(marker);
		var list = $"{BaseUrl}/view?academicYearId={Factory.SeededAcademicYearId}&search={marker}";
		var url = list + "&visibleStart=2027-01-01T00:00:00%2B05:30&visibleEnd=2027-02-01T00:00:00%2B05:30";
		var result = (await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(url, JsonOptions)).ShouldNotBeNull();
		result.TotalCount.ShouldBe(3);
		result.Items.Select(i => i.StartDate.Day).ShouldBe([6, 13, 20]);
		result.Items.All(i => i.Id == series.Id && i.StartDate == i.EndDate && i.StartTime == "09:00").ShouldBeTrue();
		var page = await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(
			url + "&skipCount=1&maxResultCount=1", JsonOptions);
		page.ShouldNotBeNull().TotalCount.ShouldBe(3);
		page.Items.Single().StartDate.Day.ShouldBe(13);
		var annual = await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(list, JsonOptions);
		annual.ShouldNotBeNull().Items.Single().StartDate.Day.ShouldBe(23);
		(await Client.GetAsync($"{BaseUrl}/items/{series.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Count_Only_Overlaps_Before_Paging_With_Written_Days_And_Instants()
	{
		var marker = $"Window{Guid.NewGuid():N}";
		var day = new DateOnly(2026, 12, 23);
		var midnight = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
		var start = midnight.AddMinutes(-330);
		var end = start.AddDays(1);
		var overlap = await CreateEventAsync(marker + "Overlap", start.AddMinutes(-10), start.AddMinutes(10));
		var clocks = await CreateEventAsync(marker + "Clocks", midnight.AddDays(-1), midnight);
		var holiday = await CreateHolidayAsync(marker + "Break", day.AddDays(-1), day);
		await CreateEventAsync(marker + "Before", start.AddHours(-1), start);
		await CreateEventAsync(marker + "After", end, end.AddHours(1));
		await CreateHolidayAsync(marker + "Next", day.AddDays(1), day.AddDays(2));

		var url = $"{BaseUrl}/view?academicYearId={Factory.SeededAcademicYearId}&search={marker}" +
			"&visibleStart=2026-12-23T00:00:00%2B05:30&visibleEnd=2026-12-24T00:00:00%2B05:30";
		var result = await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(url, JsonOptions);
		result.ShouldNotBeNull().TotalCount.ShouldBe(3);
		result.Items.Select(i => i.Id).ShouldBe([overlap.Id, clocks.Id, holiday.Id], ignoreOrder: true);
		var page = await Client.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(
			$"{url}&skipCount=1&maxResultCount=1", JsonOptions);
		page.ShouldNotBeNull().TotalCount.ShouldBe(3);
		page.Items.Single().Id.ShouldBe(result.Items[1].Id);
	}

	[Theory]
	[InlineData("visibleStart=2026-12-23")]
	[InlineData("visibleEnd=2026-12-24")]
	[InlineData("visibleStart=2026-12-23&visibleEnd=2026-12-23")]
	[InlineData("visibleStart=2026-12-24&visibleEnd=2026-12-23")]
	[InlineData("visibleStart=2026-12-01&visibleEnd=2027-01-13")]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Invalid_Visible_Window(string query)
	{
		using var response = await Client.GetAsync($"{BaseUrl}/view?academicYearId={Factory.SeededAcademicYearId}&{query}");
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Filter_Calendar_View_By_Multiple_Statuses()
	{
		var academicYearId = Factory.SeededAcademicYearId;
		var activeEvent = await CreateEventAsync("CalViewActiveStatus");
		var futureHoliday = await CreateHolidayAsync(
			"CalViewFutureStatus",
			DateOnly.FromDateTime(DateTime.UtcNow).AddDays(14),
			DateOnly.FromDateTime(DateTime.UtcNow).AddDays(15));
		var completedHoliday = await CreateHolidayAsync(
			"CalViewCompletedStatus",
			DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-14),
			DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-13));

		var response = await Client.GetAsync(
			$"{BaseUrl}/view?academicYearId={academicYearId}&Statuses=0&Statuses=2&SkipCount=0&MaxResultCount=100");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Items.Any(x => x.Id == futureHoliday.Id).ShouldBeTrue();
		body.Items.Any(x => x.Id == completedHoliday.Id).ShouldBeTrue();
		body.Items.Any(x => x.Id == activeEvent.Id).ShouldBeFalse();
		body.Items.All(x => x.Status is 0 or 2).ShouldBeTrue();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Calendar_List_And_Details_Should_Respect_Audience_Membership()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();

		var academicYearId = Factory.SeededAcademicYearId;
		var marker = $"CalScope{Guid.NewGuid():N}";
		var scopedUserId = Guid.NewGuid();
		await EnsureUserHasStageScopeAsync(scopedUserId, EmployeeTestHelper.DefaultMediumStageId);
		var audienceEmployee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "CalendarAudience");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, audienceEmployee.Id);
		audienceEmployee.UserId.ShouldNotBeNull();
		var audienceUserId = audienceEmployee.UserId.Value;
		var audienceId = await CreateAudienceGroupAsync(academicYearId, audienceEmployee.Id, audienceUserId, marker);
		var emptyGroup = await CreateAudienceGroupAsync(academicYearId, null, audienceUserId, marker + "Empty");
		var ruleMatch = await CreateAudienceGroupAsync(academicYearId, null, audienceUserId, marker + "Rule", "Test");
		var otherRule = await CreateAudienceGroupAsync(academicYearId, null, audienceUserId, marker + "OtherRule", marker);
		var publicEvent = await CreateEventAsync($"{marker}Public");
		var targetedEvent = await CreateEventAsync($"{marker}Targeted", audienceIds: [audienceId, emptyGroup]);
		var ruleEvent = await CreateEventAsync($"RuleOnly{Guid.NewGuid():N}", audienceIds: [ruleMatch]);
		var hiddenEvent = await CreateEventAsync($"OtherRule{Guid.NewGuid():N}", audienceIds: [otherRule]);
		var today = DateOnly.FromDateTime(DateTime.UtcNow);
		var targetedHoliday = await CreateHolidayAsync($"{marker}Holiday", today, today, [audienceId, emptyGroup]);
		using var scopedClient = CreateClientAs(scopedUserId);
		using var audienceClient = CreateClientAs(audienceUserId);
		scopedClient.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		audienceClient.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		scopedClient.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.Calendar.View);
		audienceClient.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.Calendar.View);

		(await audienceClient.GetAsync($"{BaseUrl}/items/{ruleEvent.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await audienceClient.GetAsync($"{BaseUrl}/items/{hiddenEvent.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		var listUrl = $"{BaseUrl}/view?academicYearId={academicYearId}&search={Uri.EscapeDataString(marker)}&SkipCount=0&MaxResultCount=100";
		var firstPage = await audienceClient.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(
			$"{BaseUrl}/view?academicYearId={academicYearId}&search={marker}&SkipCount=1&MaxResultCount=1&Sorting=title%20desc", JsonOptions);
		firstPage.ShouldNotBeNull();
		firstPage.TotalCount.ShouldBe(3);
		firstPage.Items.Single().Id.ShouldBe(publicEvent.Id);
		var publicItems = await scopedClient.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(listUrl, JsonOptions);
		publicItems.ShouldNotBeNull();
		publicItems.Items.Select(x => x.Id).ShouldBe([publicEvent.Id]);
		var window = $"&visibleStart={today.AddDays(-1):yyyy-MM-dd}T00:00:00Z&visibleEnd={today.AddDays(1):yyyy-MM-dd}T00:00:00Z";
		var scopedWindow = await scopedClient.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(listUrl + window, JsonOptions);
		scopedWindow.ShouldNotBeNull().TotalCount.ShouldBe(1);
		scopedWindow.Items.Single().Id.ShouldBe(publicEvent.Id);

		(await scopedClient.GetAsync($"{BaseUrl}/items/{publicEvent.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await scopedClient.GetAsync($"{BaseUrl}/items/{targetedEvent.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await scopedClient.GetAsync($"{BaseUrl}/items/{targetedHoliday.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

		var audienceItems = await audienceClient.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(listUrl, JsonOptions);
		audienceItems.ShouldNotBeNull();
		audienceItems.Items.Select(x => x.Id).ShouldBe([publicEvent.Id, targetedEvent.Id, targetedHoliday.Id], ignoreOrder: true);
		foreach (var item in audienceItems.Items)
		{
			var detail = await audienceClient.GetFromJsonAsync<CalendarItemDetailsDto>($"{BaseUrl}/items/{item.Id}", JsonOptions);
			detail.ShouldNotBeNull();
			item.AudienceCount.ShouldBe(item.Id == publicEvent.Id ? 0 : 2);
			detail.AudienceCount.ShouldBe(item.AudienceCount);
		}
		(await Client.GetAsync($"{BaseUrl}/items/{targetedEvent.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await Client.GetAsync($"{BaseUrl}/items/{targetedHoliday.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
		var series = await CreateSeriesAsync($"Series{Guid.NewGuid():N}", [audienceId]);
		var seriesUrl = $"{BaseUrl}/view?academicYearId={academicYearId}&search={series.Title}" +
			"&visibleStart=2027-01-06T00:00:00-08:00&visibleEnd=2027-01-07T00:00:00-08:00";
		var hidden = await scopedClient.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(seriesUrl, JsonOptions);
		hidden.ShouldNotBeNull().TotalCount.ShouldBe(0);
		var shown = await audienceClient.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(seriesUrl, JsonOptions);
		shown.ShouldNotBeNull().Items.Single().Id.ShouldBe(series.Id);
	}

	[Theory]
	[InlineData("duplicate")]
	[InlineData("unknown-status")]
	[InlineData("inactive")]
	[InlineData("disabled-login")]
	[InlineData("excluded")]
	[InlineData("reassigned")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Calendar_Should_Withdraw_Private_Items_When_Membership_Is_Invalid(string reason)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var year = Factory.SeededAcademicYearId;
		var marker = $"CalLink{Guid.NewGuid():N}";
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "CalendarLink");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var userId = employee.UserId!.Value;
		var groupId = await CreateAudienceGroupAsync(year, employee.Id, userId, marker);
		var item = await CreateEventAsync(marker, audienceIds: [groupId]);
		using var caller = CreateClientAs(userId);
		caller.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		caller.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.HR.Calendar.View);
		var details = $"{BaseUrl}/items/{item.Id}";
		(await caller.GetAsync(details)).StatusCode.ShouldBe(HttpStatusCode.OK);

		var other = await EmployeeTestHelper.CreateEmployeeAsync(Client, "CalendarOther");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, other.Id);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			if (reason == "disabled-login")
			{
				var users = services.GetRequiredService<IRepository<IdentityUser, Guid>>();
				var user = await users.GetAsync(userId);
				user.SetIsActive(false);
				await users.UpdateAsync(user);
			}
			else if (reason == "excluded")
			{
				var groups = services.GetRequiredService<IRepository<Group, Guid>>();
				var group = await groups.GetAsync(groupId);
				group.SetAudienceExclusions(null, [employee.Id]);
				await groups.UpdateAsync(group);
			}
			else
			{
				var employees = services.GetRequiredService<IEmployeeRepository>();
				var profile = await employees.GetAsync(reason == "duplicate" ? other.Id : employee.Id);
				if (reason == "unknown-status")
					typeof(Employee).GetProperty(nameof(Employee.EmployeeStatusType))!.SetValue(profile, null);
				else if (reason == "inactive")
					typeof(Employee).GetProperty(nameof(Employee.EmployeeStatusType))!.SetValue(profile, ShikshaMitra.Common.EmployeeStatusType.Inactive);
				else
					typeof(Employee).GetProperty(nameof(Employee.UserId))!.SetValue(profile, reason == "duplicate" ? userId : other.UserId);
				await employees.UpdateAsync(profile);
			}
			await unit.CompleteAsync();
		}

		var list = $"{BaseUrl}/view?academicYearId={year}&search={marker}";
		if (reason == "disabled-login")
		{
			// The account check rejects the whole session before any calendar lookup.
			(await caller.GetAsync(details)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
			(await caller.GetAsync(list)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
			return;
		}

		(await caller.GetAsync(details)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		var page = await caller.GetFromJsonAsync<PagedResultDto<CalendarViewItemDto>>(list, JsonOptions);
		page.ShouldNotBeNull();
		page.TotalCount.ShouldBe(0);
		page.Items.ShouldBeEmpty();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Get_Item_Details_Returns_404_For_Nonexistent()
	{
		var response = await Client.GetAsync($"{BaseUrl}/items/{Guid.NewGuid()}");

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	#endregion

	#region Helpers

	private async Task<EventDto> CreateSeriesAsync(string marker, List<Guid>? audience = null)
	{
		var type = await CalendarTestHelper.GetOrCreateMeetingEventTypeAsync(Client);
		var year = Factory.SeededAcademicYearId;
		using var created = await Client.PostAsJsonAsync($"{BaseUrl}/events?academicYearId={year}", new
		{
			academicYearId = year, eventTypeId = type.Id, title = marker, audienceIds = audience ?? [],
			meetingDate = "2026-12-23", startTime = "09:00", endTime = "10:00",
			isRecurring = true, recurrenceJson = """{"repeatFrequency":"Weekly","repeatUntil":"2027-01-20"}"""
		}, JsonOptions);
		created.EnsureSuccessStatusCode();
		return (await created.Content.ReadFromJsonAsync<EventDto>(JsonOptions)).ShouldNotBeNull();
	}

	private async Task<EventDto> CreateEventAsync(
		string suffix,
		DateTimeOffset? startDate = null,
		DateTimeOffset? endDate = null,
		List<Guid>? audienceIds = null)
	{
		var eventType = await CalendarTestHelper.CreateEventTypeAsync(Client, suffix);
		var academicYearId = Factory.SeededAcademicYearId;

		var input = new CreateUpdateEventDto
		{
			AcademicYearId = academicYearId,
			Title = TestDataHelper.UniqueName(suffix),
			EventTypeId = eventType.Id,
			Mode = EventMode.Offline,
			Venue = "Calendar View Test Venue",
			StartDate = startDate ?? DateTimeOffset.UtcNow,
			EndDate = endDate ?? (startDate ?? DateTimeOffset.UtcNow).AddHours(1),
			StartTime = "09:00",
			EndTime = "10:00",
			IsRecurring = false,
			AudienceIds = audienceIds ?? [],
		};

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}/events?academicYearId={academicYearId}", input, JsonOptions);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<EventDto>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create event");
	}

	private async Task<HolidayDto> CreateHolidayAsync(
		string suffix,
		DateOnly startDate,
		DateOnly endDate,
		List<Guid>? audienceIds = null)
	{
		var holidayType = await CalendarTestHelper.CreateHolidayTypeAsync(Client, suffix);
		var academicYearId = Factory.SeededAcademicYearId;

		var input = new CreateUpdateHolidayDto
		{
			AcademicYearId = academicYearId,
			HolidayName = TestDataHelper.UniqueName(suffix),
			HolidayTypeId = holidayType.Id,
			StartDate = startDate,
			EndDate = endDate,
			AudienceIds = audienceIds ?? [],
		};

		var response = await Client.PostAsJsonAsync(
			$"{BaseUrl}/holidays?academicYearId={academicYearId}", input, JsonOptions);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<HolidayDto>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create holiday");
	}

	private async Task<Guid> CreateAudienceGroupAsync(Guid academicYearId, Guid? employeeId, Guid userId, string name, string? firstNamePrefix = null)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var units = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var groups = scope.ServiceProvider.GetRequiredService<IRepository<Group, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var unit = units.Begin(requiresNew: true, isTransactional: true))
		{
			var group = Group.Create(Guid.NewGuid(), tenantId, academicYearId, name, description: null);
			if (firstNamePrefix != null)
				group.AddEmployeeRule(new GroupEmployeeRule(Guid.NewGuid(), group.Id, GroupSelectionType.RuleBased,
					EmployeeRuleField.Name, RuleOperator.StartsWith, firstNamePrefix));
			if (employeeId.HasValue)
				group.AddMember(new GroupMember(Guid.NewGuid(), group.Id, GroupMemberType.Employee, employeeId.Value, userId));
			await groups.InsertAsync(group);
			await unit.CompleteAsync();
			return group.Id;
		}
	}

	private async Task EnsureUserHasStageScopeAsync(Guid userId, Guid stageId)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var scopeRepository = scope.ServiceProvider.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		var userScopeService = scope.ServiceProvider.GetRequiredService<IUserScopeService>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var users = scope.ServiceProvider.GetRequiredService<IIdentityUserRepository>();
			await users.InsertAsync(new IdentityUser(userId, $"calendar-{userId:N}", $"{userId:N}@example.test", tenantId));
			var stages = await scope.ServiceProvider.GetRequiredService<HrMediumStageScopeReader>().GetByStageIdsAsync([stageId]);
			var stage = stages[stageId];
			await scopeRepository.InsertAsync(
				new UserScopeAssignment(
					Guid.NewGuid(),
					tenantId,
					userId: userId,
					academicYearId: stage.AcademicYearId,
					educationBoardId: stage.BoardId,
					educationMediumId: stage.MediumId,
					educationMediumStageId: stageId,
					description: "Calendar view scoped API regression"),
				autoSave: false);
			await userScopeService.InvalidateUserScopeCacheAsync(userId);
			await uow.CompleteAsync();
		}
	}

	#endregion
}
