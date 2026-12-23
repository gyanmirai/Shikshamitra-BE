using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Application.Contracts.HR.Calendar.Events;
using ShikshaMitra.Application.Contracts.HR.Calendar.Holidays;
using ShikshaMitra.Communication;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using CalendarPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Calendar;

namespace ShikshaMitra.HR.Calendar;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class CalendarAudienceReadApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	[Theory]
	[InlineData("events")]
	[InlineData("holidays")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Direct_reads_apply_the_item_year_audience_before_counting_and_paging(string resource)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var year = Factory.SeededAcademicYearId;
		var marker = $"Scope{Guid.NewGuid():N}";
		var staff = await EmployeeTestHelper.CreateEmployeeAsync(Client, "CalendarRead", factory: Factory);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, staff.Id);
		var userId = staff.UserId!.Value;
		var (member, excluded, otherYear) = await CreateAudiencesAsync(year, marker, staff.Id, userId);
		var type = resource == "events"
			? (await CalendarTestHelper.CreateEventTypeAsync(Client)).Id
			: (await CalendarTestHelper.CreateHolidayTypeAsync(Client)).Id;
		var path = $"/api/calendar/{resource}";
		var hidden = await CreateItemAsync("A", year, [excluded]);
		var allowed = await CreateItemAsync("B", year, [member]);
		var everyone = await CreateItemAsync("C", year, []);
		var wrongYear = await CreateItemAsync("D", otherYear, [member]);
		using var reader = CreateClientAs(userId);
		reader.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, CalendarPermissions.View);
		(await reader.GetAsync($"/api/calendar/items/{hidden}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await reader.GetAsync($"/api/calendar/items/{allowed}")).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await reader.GetAsync($"{path}/{hidden}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await reader.GetAsync($"{path}/{wrongYear}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await reader.GetAsync($"{path}/{allowed}")).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await reader.GetAsync($"{path}/{everyone}")).StatusCode.ShouldBe(HttpStatusCode.OK);
		using var announcement = await reader.PostAsJsonAsync($"{path}/{hidden}/communication/announcement",
			new CalendarCommunicationRequestDto { Channels = { CommunicationChannelType.InApp }, PublishImmediately = false });
		announcement.StatusCode.ShouldBe(HttpStatusCode.NotFound);

		foreach (var route in new[] { path, $"{path}/by-type/{type}", $"{path}/by-status/0" })
		{
			var page = await reader.GetFromJsonAsync<JsonElement>($"{route}?search={marker}&maxResultCount=1");
			page.GetProperty("totalCount").GetInt64().ShouldBe(2);
			page.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(allowed);
		}
		var next = await reader.GetFromJsonAsync<JsonElement>($"{path}?academicYearId={year}&search={marker}&skipCount=1&maxResultCount=1");
		next.GetProperty("totalCount").GetInt64().ShouldBe(2);
		next.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(everyone);

		// The ability to manage items does not widen a scoped account's read access.
		reader.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			$"{CalendarPermissions.View},{CalendarPermissions.Add},{CalendarPermissions.Delete}");
		(await reader.GetAsync($"{path}/{hidden}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await reader.GetAsync($"{path}/{allowed}")).StatusCode.ShouldBe(HttpStatusCode.OK);
		reader.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, CalendarPermissions.Add);
		(await reader.GetAsync($"{path}/{allowed}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await Client.GetAsync($"{path}/{hidden}")).StatusCode.ShouldBe(HttpStatusCode.OK);
		var management = await Client.GetFromJsonAsync<JsonElement>($"{path}?academicYearId={year}&search={marker}");
		management.GetProperty("totalCount").GetInt64().ShouldBe(3);

		async Task<Guid> CreateItemAsync(string label, Guid itemYear, List<Guid> groups)
		{
			var start = DateTimeOffset.UtcNow.AddDays(14);
			var url = $"{path}?academicYearId={itemYear}";
			using var response = resource == "events"
				? await Client.PostAsJsonAsync(url, new CreateUpdateEventDto
				{
					Title = marker + label, EventTypeId = type, AcademicYearId = itemYear,
					StartDate = start, EndDate = start.AddHours(1), StartTime = "09:00", EndTime = "10:00",
					Venue = "Synthetic venue", AudienceIds = groups
				})
				: await Client.PostAsJsonAsync(url, new CreateUpdateHolidayDto
				{
					HolidayName = marker + label, HolidayTypeId = type, AcademicYearId = itemYear,
					StartDate = DateOnly.FromDateTime(start.UtcDateTime), EndDate = DateOnly.FromDateTime(start.UtcDateTime),
					AudienceIds = groups
				});
			response.EnsureSuccessStatusCode();
			return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
		}
	}

	[Theory]
	[InlineData("events")]
	[InlineData("holidays")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Editors_must_be_in_the_existing_audience_to_change_or_remove_an_item(string resource)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var year = Factory.SeededAcademicYearId;
		var marker = $"Edit{Guid.NewGuid():N}";
		var staff = await EmployeeTestHelper.CreateEmployeeAsync(Client, "CalendarEdit", factory: Factory);
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, staff.Id);
		var userId = staff.UserId!.Value;
		var (member, excluded, _) = await CreateAudiencesAsync(year, marker, staff.Id, userId);
		var type = resource == "events"
			? (await CalendarTestHelper.CreateEventTypeAsync(Client)).Id
			: (await CalendarTestHelper.CreateHolidayTypeAsync(Client)).Id;
		var path = $"/api/calendar/{resource}";
		using var editor = CreateClientAs(userId);
		editor.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		editor.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			$"{CalendarPermissions.View},{CalendarPermissions.Add},{CalendarPermissions.Delete}");
		var start = DateTimeOffset.UtcNow.AddDays(14);
		object Item(string suffix, Guid group) => resource == "events"
			? new CreateUpdateEventDto
			{
				Title = marker + suffix, EventTypeId = type, AcademicYearId = year,
				StartDate = start, EndDate = start.AddHours(1), StartTime = "09:00", EndTime = "10:00",
				Venue = "Synthetic venue", AudienceIds = [group]
			}
			: new CreateUpdateHolidayDto
			{
				HolidayName = marker + suffix, HolidayTypeId = type, AcademicYearId = year,
				StartDate = DateOnly.FromDateTime(start.UtcDateTime), EndDate = DateOnly.FromDateTime(start.UtcDateTime),
				AudienceIds = [group]
			};

		async Task<string> CreateAsEditorAsync(string suffix, Guid group)
		{
			using var response = await editor.PostAsJsonAsync($"{path}?academicYearId={year}", Item(suffix, group));
			response.EnsureSuccessStatusCode();
			var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
			return $"{path}/{id}";
		}

		// A planner may schedule on behalf of another group without becoming a member.
		var otherGroup = await CreateAsEditorAsync("Other", excluded);
		(await editor.GetAsync(otherGroup)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		var own = await CreateAsEditorAsync("Member", member);
		(await editor.PutAsJsonAsync(own, Item("Moved", excluded))).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await editor.GetAsync(own)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

		using var deniedUpdate = await editor.PutAsJsonAsync(otherGroup, Item("ShouldNotChange", member));
		using var deniedDelete = await editor.DeleteAsync(own);
		new[] { deniedUpdate.StatusCode, deniedDelete.StatusCode }.ShouldBe(
			new[] { HttpStatusCode.NotFound, HttpStatusCode.NotFound });
		var unchanged = await Client.GetFromJsonAsync<JsonElement>(otherGroup);
		unchanged.GetProperty("audienceIds").EnumerateArray().Single().GetGuid().ShouldBe(excluded);
		(await Client.GetAsync(own)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await Client.PutAsJsonAsync(otherGroup, Item("Restored", member))).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await Client.DeleteAsync(own)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

		using var reader = CreateClientAs(userId);
		reader.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, CalendarPermissions.View);
		(await reader.GetAsync(otherGroup)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await reader.PutAsJsonAsync(otherGroup, Item("Denied", member))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await reader.DeleteAsync(otherGroup)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		editor.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		editor.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, CalendarPermissions.Add);
		(await editor.PutAsJsonAsync(otherGroup, Item("Updated", member))).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await editor.DeleteAsync(otherGroup)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		editor.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		editor.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, CalendarPermissions.Delete);
		(await editor.PutAsJsonAsync(otherGroup, Item("Denied", member))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await editor.DeleteAsync(otherGroup)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
	}

	private async Task<(Guid Member, Guid Excluded, Guid OtherYear)> CreateAudiencesAsync(
		Guid year, string name, Guid staffId, Guid userId)
	{
		using var scope = Factory.Services.CreateScope();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var otherYear = await scope.ServiceProvider.GetRequiredService<AcademicYearManager>()
			.CreateAsync($"Cal-{name[^8..]}", new(2037, 4, 1), new(2038, 3, 31));
		await scope.ServiceProvider.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(otherYear);
		var groups = scope.ServiceProvider.GetRequiredService<IRepository<Group, Guid>>();
		var group = Group.Create(Guid.NewGuid(), tenantId, year, name, description: null);
		group.AddMember(new GroupMember(Guid.NewGuid(), group.Id, GroupMemberType.Employee, staffId, userId));
		var excluded = Group.Create(Guid.NewGuid(), tenantId, year, name + "Other", description: null);
		excluded.AddMember(new GroupMember(Guid.NewGuid(), excluded.Id, GroupMemberType.Employee, staffId, userId));
		excluded.SetAudienceExclusions(null, [staffId]);
		await groups.InsertAsync(group);
		await groups.InsertAsync(excluded);
		await unit.CompleteAsync();
		return (group.Id, excluded.Id, otherYear.Id);
	}
}
