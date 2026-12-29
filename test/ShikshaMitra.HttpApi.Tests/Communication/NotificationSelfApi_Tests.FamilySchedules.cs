using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

public partial class NotificationSelfApi_Tests
{
	[Fact]
	public async Task Family_schedule_responses_are_child_specific_and_parent_only()
	{
		var guardian = await CreatePersonalUserAsync();
		var studentAccount = await CreatePersonalUserAsync();
		var firstChild = await SeedLinkedStudentAsync(guardian, "guardian", "mother");
		var secondChild = await SeedLinkedStudentAsync(guardian, "guardian", "mother");
		var uninvitedChild = await SeedLinkedStudentAsync(guardian, "guardian", "mother");
		var student = await SeedLinkedStudentAsync(studentAccount, "student", "self");
		var id = Guid.NewGuid();
		var registrationId = Guid.NewGuid();
		var start = DateTime.UtcNow.Date.AddDays(2).AddHours(10);
		var historyStart = start.AddDays(-5);
		var key = SchoolScheduleRecurrence.Key(start);
		var cancelledKey = SchoolScheduleRecurrence.Key(start.AddDays(1));
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			foreach (var user in await db.Set<IdentityUser>().Where(user => user.Id == guardian || user.Id == studentAccount).ToListAsync())
				user.SetEmailConfirmed(true);
			var entry = new SchoolSchedule(id, tenantId, Factory.SeededAcademicYearId, Guid.Parse(TestAuthHandler.TestUserId), DateTimeOffset.UtcNow);
			var state = new SchoolScheduleState
			{
				Form = new SchoolScheduleInput
				{
					Id = id, Kind = "Meeting", Title = "Family meeting", ResponseMode = "Rsvp", TimeZone = "Asia/Kolkata",
					StartLocal = start, EndLocal = start.AddHours(1), Description = "Family details",
					Repeat = new SchoolScheduleRepeat { Frequency = "Daily", Count = 2, EndMode = "After" }
				},
				Invitees =
				[
					new SchoolScheduleInvitee(Guid.NewGuid(), guardian, "Guardian", false, firstChild, "guardian")
					{
						PortalAssociations = [new(firstChild, "guardian"), new(secondChild, "guardian")]
					},
					new SchoolScheduleInvitee(Guid.NewGuid(), studentAccount, "Student", false, student, "student")
				]
			};
			// Simulate a legacy account-level response recorded for the first child only.
			state.Responses[key] = new() { [guardian] = new("Accepted", 0) };
			state.Exceptions[cancelledKey] = new(true);
			state.Save(entry);
			db.Add(entry);
			var registrationEntry = new SchoolSchedule(registrationId, tenantId, Factory.SeededAcademicYearId,
				Guid.Parse(TestAuthHandler.TestUserId), DateTimeOffset.UtcNow);
			var registration = new SchoolScheduleState
			{
				Form = new SchoolScheduleInput
				{
					Id = registrationId, Kind = "Event", Title = "Registered event", ResponseMode = "Registration",
					TimeZone = "Asia/Kolkata", StartLocal = start, EndLocal = start.AddHours(1), Capacity = 10
				},
				Invitees = state.Invitees
			};
			registration.Save(registrationEntry);
			db.Add(registrationEntry);
			foreach (var kind in new[] { "Meeting", "Event" })
			{
				var historyId = Guid.NewGuid();
				var historyEntry = new SchoolSchedule(historyId, tenantId, Factory.SeededAcademicYearId,
					Guid.Parse(TestAuthHandler.TestUserId), DateTimeOffset.UtcNow);
				var historyState = new SchoolScheduleState
				{
					Form = new SchoolScheduleInput
					{
						Id = historyId, Kind = kind, Title = "Past " + kind, TimeZone = "Asia/Kolkata",
						StartLocal = historyStart, EndLocal = historyStart.AddHours(1),
						Repeat = kind == "Meeting" ? new SchoolScheduleRepeat { Frequency = "Daily", Count = 2, EndMode = "After" } : null
					},
					Invitees = state.Invitees
				};
				historyState.Save(historyEntry);
				db.Add(historyEntry);
			}
			await uow.CompleteAsync();
		}

		const string route = "/api/communication/family/schedules";
		string Detail(Guid child, string? occurrence = null) => $"{route}/{id}?studentId={child}&occurrenceKey={occurrence ?? key}";
		string Window(Guid child) => $"{route}?studentId={child}&from={start:yyyy-MM-dd}&to={start.AddDays(1):yyyy-MM-dd}";
		using var parent = CreateClientAs(guardian);
		using var studentClient = CreateClientAs(studentAccount);
		var first = await parent.GetFromJsonAsync<FamilySchoolScheduleItem>(Detail(firstChild), JsonOptions);
		var second = await parent.GetFromJsonAsync<FamilySchoolScheduleItem>(Detail(secondChild), JsonOptions);
		Assert.Equal("Accepted", first!.Response);
		Assert.Equal("Pending", second!.Response);
		Assert.True(first.CanRespond && second.CanRespond);
		var calendar = await parent.GetFromJsonAsync<FamilySchoolScheduleList>(Window(secondChild), JsonOptions);
		Assert.Equal(new[] { "Upcoming", "Cancelled" }, calendar!.Items.Where(item => item.Id == id).Select(item => item.Status));
		var cancelled = await parent.GetFromJsonAsync<FamilySchoolScheduleItem>(Detail(secondChild, cancelledKey), JsonOptions);
		Assert.False(cancelled!.CanRespond);
		Assert.Null(cancelled.Description);
		var other = await parent.GetFromJsonAsync<FamilySchoolScheduleList>(Window(uninvitedChild), JsonOptions);
		Assert.DoesNotContain(other!.Items, item => item.Id == id);
		var before = DateTime.UtcNow.Date;
		var history = await parent.GetFromJsonAsync<FamilySchoolSchedulePage>(
			$"{route}/past?studentId={secondChild}&before={before:yyyy-MM-dd}&page=1&pageSize=1", JsonOptions);
		Assert.Equal(3, history!.TotalCount);
		Assert.Equal(SchoolScheduleRecurrence.Key(historyStart.AddDays(1)), Assert.Single(history.Items).OccurrenceKey);
		var previous = await parent.GetFromJsonAsync<FamilySchoolSchedulePage>(
			$"{route}/past?studentId={secondChild}&before={before:yyyy-MM-dd}&page=2&pageSize=1", JsonOptions);
		Assert.Equal(SchoolScheduleRecurrence.Key(historyStart), Assert.Single(previous!.Items).OccurrenceKey);
		var last = await parent.GetFromJsonAsync<FamilySchoolSchedulePage>(
			$"{route}/past?studentId={secondChild}&before={before:yyyy-MM-dd}&page=9&pageSize=1", JsonOptions);
		Assert.Equal(3, last!.Page);
		Assert.NotEqual(previous.Items[0].Id, Assert.Single(last.Items).Id);
		var emptyHistory = await parent.GetFromJsonAsync<FamilySchoolSchedulePage>(
			$"{route}/past?studentId={uninvitedChild}&before={before:yyyy-MM-dd}", JsonOptions);
		Assert.Equal(0, emptyHistory!.TotalCount);
		using var denied = await parent.GetAsync(Detail(uninvitedChild));
		Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);

		var response = new FamilySchoolScheduleResponse(secondChild, key, "Declined");
		using var changed = await parent.PostAsJsonAsync($"{route}/{id}/respond", response, JsonOptions);
		changed.EnsureSuccessStatusCode();
		using var repeated = await parent.PostAsJsonAsync($"{route}/{id}/respond", response, JsonOptions);
		repeated.EnsureSuccessStatusCode();
		Assert.Equal("Accepted", (await parent.GetFromJsonAsync<FamilySchoolScheduleItem>(Detail(firstChild), JsonOptions))!.Response);
		Assert.Equal("Declined", (await parent.GetFromJsonAsync<FamilySchoolScheduleItem>(Detail(secondChild), JsonOptions))!.Response);

		var studentView = await studentClient.GetFromJsonAsync<FamilySchoolScheduleItem>(Detail(student), JsonOptions);
		Assert.False(studentView!.CanRespond);
		Assert.Null(studentView.Response);
		var eventView = await parent.GetFromJsonAsync<FamilySchoolScheduleItem>(
			$"{route}/{registrationId}?studentId={firstChild}&occurrenceKey={key}", JsonOptions);
		Assert.False(eventView!.CanRespond);
		Assert.Null(eventView.Response);
		using var eventRegistration = await parent.PostAsJsonAsync($"/api/communication/schedules/{registrationId}/respond",
			new SchoolScheduleResponse(key, "Registered"), JsonOptions);
		eventRegistration.EnsureSuccessStatusCode();
		using var studentWrite = await studentClient.PostAsJsonAsync($"{route}/{id}/respond", new FamilySchoolScheduleResponse(student, key, "Accepted"), JsonOptions);
		Assert.Equal(HttpStatusCode.Forbidden, studentWrite.StatusCode);
		using var legacyStudentWrite = await studentClient.PostAsJsonAsync($"/api/communication/schedules/{id}/respond", new SchoolScheduleResponse(key, "Accepted"), JsonOptions);
		legacyStudentWrite.EnsureSuccessStatusCode();
		await RevokeLinkAsync(guardian, secondChild);
		using var revoked = await parent.GetAsync(Detail(secondChild));
		Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
		Assert.Equal("Accepted", (await parent.GetFromJsonAsync<FamilySchoolScheduleItem>(Detail(firstChild), JsonOptions))!.Response);
	}
}
