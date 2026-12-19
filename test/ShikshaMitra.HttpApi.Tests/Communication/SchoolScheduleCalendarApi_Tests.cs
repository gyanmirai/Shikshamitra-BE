using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Communication)]
public class SchoolScheduleCalendarApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Calendar_returns_occurrences_and_authorized_drafts_with_status_and_detail()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var yearId = Factory.SeededAcademicYearId;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.Parse(TestAuthHandler.TestUserId);
		var now = DateTimeOffset.UtcNow;
		var start = now.UtcDateTime.Date.AddDays(-1).AddHours(10);
		var seriesId = Guid.NewGuid();
		var draftId = Guid.NewGuid();
		var undatedId = Guid.NewGuid();
		var invitedId = Guid.NewGuid();
		var historicalId = Guid.NewGuid();
		var hiddenId = Guid.NewGuid();
		DateTime draftDate;
		var cancelledKey = SchoolScheduleRecurrence.Key(start.AddDays(1));
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>()
				.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
			var year = await services.GetRequiredService<IAcademicYearRepository>().GetAsync(yearId);
			draftDate = start <= year.EndDate.Date ? start : year.EndDate.Date.AddDays(-1).AddHours(10);
			if (draftDate < year.StartDate) draftDate = year.StartDate.Date.AddHours(10);
			var db = await services.GetRequiredService<Volo.Abp.EntityFrameworkCore.IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var series = MakeState(seriesId, start);
			series.Form.Repeat = new() { Frequency = "Daily", EndMode = "After", Count = 3 };
			series.Exceptions[cancelledKey] = new(true);
			Save(seriesId, userId, series);
			Save(draftId, userId, MakeState(draftId, draftDate), scheduled: false);
			Save(undatedId, userId, MakeState(undatedId, null), scheduled: false);
			var invited = MakeState(invitedId, start);
			invited.Form.Private = true;
			invited.Form.Description = "Private agenda";
			invited.Form.Repeat = new() { Frequency = "Daily", EndMode = "After", Count = 3 };
			invited.Exceptions[cancelledKey] = new(true, Invitees: [new(userId, userId, "Participant", false)]);
			Save(invitedId, Guid.NewGuid(), invited);
			var historical = MakeState(historicalId, start);
			historical.Form.Private = true;
			historical.Form.Description = "Private agenda";
			historical.Form.Repeat = new() { Frequency = "Daily", EndMode = "After", Count = 2 };
			historical.Invitees = [new(userId, userId, "Participant", false)];
			historical.Cutoff = start.AddDays(1).Date;
			historical.Cancelled = true;
			Save(historicalId, Guid.NewGuid(), historical);
			Save(hiddenId, Guid.NewGuid(), MakeState(hiddenId, start));
			await unit.CompleteAsync();

			SchoolScheduleState MakeState(Guid id, DateTime? date) => new()
			{
				Form = new SchoolScheduleInput
				{
					Id = id, AcademicYearId = yearId, Title = $"Calendar {id}", Kind = "Meeting",
					StartLocal = date, EndLocal = date?.AddHours(1), TimeZone = "UTC"
				}
			};
			void Save(Guid id, Guid organizer, SchoolScheduleState state, bool scheduled = true)
			{
				var entry = new SchoolSchedule(id, tenantId, yearId, organizer, now);
				state.Save(entry, scheduled);
				db.Add(entry);
			}
		}

		string Window(DateTime from, DateTime to) => $"/api/communication/schedules/calendar?academicYearId={yearId}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";
		var url = Window(start.Date, start.Date.AddDays(5));
		var items = (await Client.GetFromJsonAsync<List<SchoolScheduleCalendarItem>>(url + "&status=All", JsonOptions))!;
		var occurrences = items.Where(item => item.Id == seriesId).ToList();
		Assert.Equal(new[] { "Completed", "Cancelled", "Scheduled" }, occurrences.Select(item => item.State));
		Assert.All(occurrences, item => Assert.True(item.CanManage && item.Recurring && item.Version.Length > 0));
		var invitedItem = Assert.Single(items.Where(item => item.Id == invitedId));
		Assert.False(invitedItem.CanManage);
		Assert.Empty(invitedItem.Version);
		Assert.Equal(cancelledKey, invitedItem.Date.Key);
		Assert.Equal("Cancelled", invitedItem.State);
		Assert.DoesNotContain(items, item => item.Id == undatedId || item.Id == hiddenId);
		var filtered = (await Client.GetFromJsonAsync<List<SchoolScheduleCalendarItem>>(url + "&status=Cancelled", JsonOptions))!;
		Assert.Equal(cancelledKey, Assert.Single(filtered.Where(item => item.Id == seriesId)).Date.Key);
		var legacy = (await Client.GetFromJsonAsync<List<SchoolScheduleCalendarItem>>(url, JsonOptions))!;
		Assert.Equal(2, legacy.Count(item => item.Id == seriesId));
		var exactStart = new DateTimeOffset(start).ToOffset(TimeSpan.FromMinutes(330));
		string InstantWindow(DateTimeOffset from, DateTimeOffset to) =>
			$"/api/communication/schedules/calendar?academicYearId={yearId}&from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}&status=All";
		var overlapping = (await Client.GetFromJsonAsync<List<SchoolScheduleCalendarItem>>(InstantWindow(exactStart.AddMinutes(30), exactStart.AddMinutes(45)), JsonOptions))!;
		Assert.Equal(SchoolScheduleRecurrence.Key(start), Assert.Single(overlapping.Where(item => item.Id == seriesId)).Date.Key);
		var exclusive = (await Client.GetFromJsonAsync<List<SchoolScheduleCalendarItem>>(InstantWindow(exactStart.AddHours(1), exactStart.AddHours(2)), JsonOptions))!;
		Assert.DoesNotContain(exclusive, item => item.Id == seriesId);
		var nonmatchingScope = (await Client.GetFromJsonAsync<List<SchoolScheduleCalendarItem>>(url + $"&status=All&boardId={Guid.NewGuid()}", JsonOptions))!;
		Assert.DoesNotContain(nonmatchingScope, item => item.Id == seriesId);
		var drafts = (await Client.GetFromJsonAsync<List<SchoolScheduleCalendarItem>>(Window(draftDate.Date, draftDate.Date.AddDays(1)) + "&status=Draft", JsonOptions))!;
		var draft = Assert.Single(drafts.Where(item => item.Id == draftId));
		Assert.DoesNotContain(drafts, item => item.Id == undatedId);
		var cancelled = await Client.GetFromJsonAsync<SchoolScheduleDetail>($"/api/communication/schedules/{seriesId}?occurrenceKey={cancelledKey}", JsonOptions);
		Assert.Equal("Cancelled", cancelled!.State);
		Assert.Equal(cancelledKey, cancelled.Occurrence?.Key);
		Assert.False(cancelled.CanRespond);
		var invitedDetail = await Client.GetFromJsonAsync<SchoolScheduleDetail>($"/api/communication/schedules/{invitedId}?occurrenceKey={cancelledKey}", JsonOptions);
		Assert.Equal("Cancelled", invitedDetail!.State);
		Assert.Null(invitedDetail.Form.Description);
		Assert.False(invitedDetail.CanManage || invitedDetail.CanRespond);
		var historicalDetail = await Client.GetFromJsonAsync<SchoolScheduleDetail>($"/api/communication/schedules/{historicalId}?occurrenceKey={SchoolScheduleRecurrence.Key(start)}", JsonOptions);
		Assert.Equal("Completed", historicalDetail!.State);
		Assert.Null(historicalDetail.Form.Description);
		using var outsideInvitation = await Client.GetAsync($"/api/communication/schedules/{invitedId}?occurrenceKey={SchoolScheduleRecurrence.Key(start)}");
		Assert.Equal(HttpStatusCode.NotFound, outsideInvitation.StatusCode);
		using var outsideSeries = await Client.GetAsync($"/api/communication/schedules/{seriesId}?occurrenceKey={SchoolScheduleRecurrence.Key(start.AddDays(6))}");
		Assert.Equal(HttpStatusCode.NotFound, outsideSeries.StatusCode);
		var draftDetail = await Client.GetFromJsonAsync<SchoolScheduleDetail>($"/api/communication/schedules/{draftId}?occurrenceKey={draft.Date.Key}", JsonOptions);
		Assert.Equal("Draft", draftDetail!.State);
		Assert.Equal(draft.Date.Key, draftDetail.Occurrence?.Key);
	}
}
