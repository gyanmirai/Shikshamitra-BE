using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Application.Contracts.HR.Calendar.CalendarView;
using ShikshaMitra.Application.Contracts.HR.Calendar.Events;
using ShikshaMitra.Application.Contracts.HR.Calendar.Holidays;
using ShikshaMitra.Application.HR.Calendar.CalendarView;
using ShikshaMitra.Controllers.HR.Calendar;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HttpApi.Controllers.HR.Calendar;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.HR.Calendar;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class CalendarHistoryApi_Tests(ShikshaMitraApiTestFactory factory, ITestOutputHelper output)
{
	[Fact]
	public async Task Calendar_lists_do_not_construct_the_announcement_pipeline()
	{
		var events = Substitute.For<IEventAppService>();
		var holidays = Substitute.For<IHolidayAppService>();
		// Read-only callers do not need the communication service or its channel gateways.
		using var services = new ServiceCollection().AddSingleton(events).AddSingleton(holidays).BuildServiceProvider();
		var eventList = ActivatorUtilities.CreateInstance<EventController>(services);
		var holidayList = ActivatorUtilities.CreateInstance<HolidayController>(services);
		var eventQuery = new GetEventListRequestDto();
		var holidayQuery = new GetHolidayListRequestDto();
		await eventList.GetListAsync(eventQuery);
		await holidayList.GetListAsync(holidayQuery);
		await events.Received(1).GetListAsync(eventQuery);
		await holidays.Received(1).GetListAsync(holidayQuery);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public Task Excludes_expired_series_before_loading_schedules_and_audiences() =>
		new CalendarHistoryScenario(factory, output).CheckAsync(32);
}

[Collection(ApiTestCollection.Name)]
public class CalendarHistoryPostgres_Tests(ITestOutputHelper output)
{
	[PayrollPostgresFact]
	public async Task Expired_series_do_not_increase_calendar_candidate_rows()
	{
		using var factory = new PayrollPostgresTestFactory();
		await new CalendarHistoryScenario(factory, output).CheckAsync(2000);
	}
}

internal sealed class CalendarHistoryScenario(ShikshaMitraApiTestFactory factory, ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory)
{
	public async Task CheckAsync(int expiredCount)
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var type = await CalendarTestHelper.GetOrCreateMeetingEventTypeAsync(Client);
		var year = Factory.SeededAcademicYearId;
		var prefix = $"Series{Guid.NewGuid():N}";
		var start = new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.FromHours(14));
		var range = VisibleCalendarRange.Create(start, start.AddDays(1))!;
		var day = new DateTimeOffset(start.Date, TimeSpan.Zero);
		Event Meeting(string title, string json, int daysAgo = 7) =>
			Event.CreateMeetingEvent(tenantId, year, prefix + title, type.Id, day.AddDays(-daysAgo),
				"09:00", "10:00", isRecurring: true, recurrenceJson: json);
		var expected = new[]
		{
			Meeting("A", """{"repeatFrequency":"Daily","repeatUntil":"2026-12-30"}"""),
			Meeting("B", """{"repeatFrequency":"Daily","repeatUntil":"2026-12-29T18:30:00.000Z"}"""),
			Meeting("C", """{"repeatUntil": "2026-12-31", "repeatFrequency":"Daily"}"""),
			Meeting("D", "{", 0)
		};
		var history = Enumerable.Range(0, expiredCount).Select(i =>
			Meeting($"Expired{i}", """{"repeatFrequency":"Daily","repeatUntil":"2026-12-29"}""", 365 + i));
		var rows = history.Concat(expected).ToArray();
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var repository = services.GetRequiredService<IEventRepository>();
		int candidates;
		using (var unit = units.Begin(requiresNew: true))
		{
			await repository.InsertManyAsync(rows, autoSave: true);
			var query = (await repository.GetQueryableAsync())
				.Where(e => e.AcademicYearId == year && e.Title.StartsWith(prefix));
			candidates = await range.Filter(query).CountAsync();
			await unit.CompleteAsync();
		}

		try
		{
			var filter = $"academicYearId={year}&search={prefix}&skipCount=1&maxResultCount=2";
			var url = $"/api/calendar/view?{filter}&visibleStart=2026-12-30T00:00:00%2B14:00&visibleEnd=2026-12-31T00:00:00%2B14:00";
			var view = await GetAndReadAsync<PagedResultDto<CalendarViewItemDto>>(url);
			view.TotalCount.ShouldBe(expected.Length);
			view.Items.Select(e => e.Id).ShouldBe(new[] { expected[1].Id, expected[2].Id });
			var list = await GetAndReadAsync<PagedResultDto<EventDto>>(
				$"/api/calendar/events?{filter}&fromDate=2026-12-30&toDate=2026-12-30");
			list.TotalCount.ShouldBe(expected.Length);
			list.Items.Select(e => e.Id).ShouldBe(new[] { expected[1].Id, expected[2].Id });
			output.WriteLine($"Visible range projected {candidates} candidates from {rows.Length} stored meetings.");
			if (Factory is PayrollPostgresTestFactory)
				await MeasureAsync(url, expected.Length);
			candidates.ShouldBe(expected.Length);
		}
		finally
		{
			if (Factory is not PayrollPostgresTestFactory)
			{
				using var cleanup = units.Begin(requiresNew: true);
				await repository.DeleteManyAsync(rows.Select(e => e.Id));
				await cleanup.CompleteAsync();
			}
		}
	}

	private async Task MeasureAsync(string url, int total)
	{
		async Task<double> SampleAsync()
		{
			var start = Stopwatch.GetTimestamp();
			var result = await GetAndReadAsync<PagedResultDto<CalendarViewItemDto>>(url);
			result.TotalCount.ShouldBe(total);
			return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
		}

		var samples = new double[20];
		for (var i = 0; i < samples.Length; i += 2)
			(await Task.WhenAll(SampleAsync(), SampleAsync())).CopyTo(samples, i);
		Array.Sort(samples);
		output.WriteLine($"Calendar view, two callers, warm n=20, p50 {samples[9]:F1} ms, p95 {samples[18]:F1} ms, p99 {samples[19]:F1} ms, errors 0.");
	}
}
