using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Linq;
using System.Net.Http.Json;
using System.Net;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using ShikshaMitra.Academic.Timetable.RoomAvailability;
using System.Text.Json;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.TenantSettings;

public class AcademicSetupPagingFactory : AcademicSetupValidationFactory
{
	public ConcurrentQueue<string> Commands { get; } = new();
	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureServices(services => services.Configure<AbpDbContextOptions>(options => options.PreConfigure(context =>
			context.DbContextOptions.AddInterceptors(new AcademicReadRecorder(Commands)))));
	}
	private sealed class AcademicReadRecorder(ConcurrentQueue<string> commands) : DbCommandInterceptor
	{
		public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData data, InterceptionResult<DbDataReader> result)
		{ commands.Enqueue(command.CommandText); return result; }
		public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
		{ commands.Enqueue(command.CommandText); return ValueTask.FromResult(result); }
	}
	public record Branch(Guid YearId, Guid BoardId, Guid MediumId, Guid StageId, Guid StandardId, Guid DivisionId);

	public async Task<Branch> SeedBranchAsync(Guid? shiftId = null)
	{
		var stageId = await SeedStageAsync();
		using var scope = Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var stage = await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().GetAsync(stageId);
		var standard = await services.GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Class 1", 6, shiftId);
		await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(standard, true);
		var division = await services.GetRequiredService<DivisionManager>().CreateAsync(standard.Id, "A", 40);
		await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, true);
		var result = new Branch(stage.EducationMedium.EducationBoard.AcademicYearId,
			stage.EducationMedium.EducationBoardId, stage.EducationMediumId, stage.Id, standard.Id, division.Id);
		await unit.CompleteAsync();
		return result;
	}

	public async Task SetScopeAsync(Branch? branch)
	{
		using var scope = Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.Parse(TestAuthHandler.TestUserId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var assignments = services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		await assignments.DeleteAsync(x => x.UserId == userId, autoSave: true);
		await assignments.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: userId,
			academicYearId: branch?.YearId, divisionId: branch?.DivisionId), autoSave: true);
		await services.GetRequiredService<IUserScopeService>().InvalidateUserScopeCacheAsync(userId);
		await unit.CompleteAsync();
	}
	public async Task<Guid> SeedRoomAsync(string name, bool foreign = false, int capacity = 20)
	{
		using var scope = Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(foreign ? Guid.NewGuid() : Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var building = await services.GetRequiredService<IRepository<Building, Guid>>().InsertAsync(new Building { BuildingName = "Reference test", TotalFloors = 1 }, true);
		var floor = await services.GetRequiredService<IRepository<Floor, Guid>>().InsertAsync(new Floor { BuildingId = building.Id, FloorName = "Ground", TotalRoom = 10 }, true);
		var type = await services.GetRequiredService<IRepository<RoomType, Guid>>().InsertAsync(new RoomType { RoomTypeName = "Classroom", ShortName = "CR" }, true);
		var room = await services.GetRequiredService<IRepository<Room, Guid>>().InsertAsync(new Room {
			RoomName = name, BuildingId = building.Id, FloorId = floor.Id, RoomTypeId = type.Id, Capacity = capacity }, true);
		await unit.CompleteAsync();
		return room.Id;
	}
}

[Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class AcademicSetupPagingApi_Tests(AcademicSetupPagingFactory factory) : IClassFixture<AcademicSetupPagingFactory>
{
	public class Identifier { public Guid Id { get; set; } }

	[Fact]
	public async Task Increasing_room_capacity_raises_assigned_division_strength_across_academic_years()
	{
		using var client = factory.CreateClient();
		await factory.SeedStageAsync();
		var shift = await CreateShiftAsync(client, "Capacity shift", "07:00", "12:00");
		var currentYear = await factory.SeedBranchAsync(shift);
		var anotherYear = await factory.SeedBranchAsync(shift);
		await factory.SetScopeAsync(null);
		var roomId = await factory.SeedRoomAsync("Shared classroom");
		var room = (await client.GetFromJsonAsync<RoomDto>($"/api/app/room/{roomId}"))!;
		var assignedDivisions = new List<Guid>();
		foreach (var branch in new[] { currentYear, anotherYear })
		{
			using var created = await client.PostAsJsonAsync("/api/app/division", new {
				name = "Room owner", strength = 20, standardId = branch.StandardId, roomNumber = roomId.ToString() });
			created.EnsureSuccessStatusCode();
			var division = (await created.Content.ReadFromJsonAsync<DivisionDto>())!;
			division.Strength.ShouldBe(20);
			assignedDivisions.Add(division.Id);
		}

		var input = new CreateUpdateRoomDto {
			RoomName = room.RoomName, BuildingId = room.BuildingId, FloorId = room.FloorId, RoomTypeId = room.RoomTypeId,
			ColumnRows = [25], BenchCapacity = 2 };
		using var increased = await client.PutAsJsonAsync($"/api/institute-setup/rooms/{roomId}", input);
		increased.StatusCode.ShouldBe(HttpStatusCode.OK, await increased.Content.ReadAsStringAsync());
		(await increased.Content.ReadFromJsonAsync<RoomDto>())!.Capacity.ShouldBe(50);
		foreach (var divisionId in assignedDivisions)
			(await client.GetFromJsonAsync<DivisionDto>($"/api/app/division/{divisionId}"))!.Strength.ShouldBe(50);
		(await client.GetFromJsonAsync<DivisionDto>($"/api/app/division/{currentYear.DivisionId}"))!.Strength.ShouldBe(40);

		input.ColumnRows = [10];
		using var decreased = await client.PutAsJsonAsync($"/api/institute-setup/rooms/{roomId}", input);
		decreased.EnsureSuccessStatusCode();
		(await decreased.Content.ReadFromJsonAsync<RoomDto>())!.Capacity.ShouldBe(20);
		input.ColumnRows = [12];
		using var increasedAgain = await client.PutAsJsonAsync($"/api/institute-setup/rooms/{roomId}", input);
		increasedAgain.EnsureSuccessStatusCode();
		(await increasedAgain.Content.ReadFromJsonAsync<RoomDto>())!.Capacity.ShouldBe(24);
		foreach (var divisionId in assignedDivisions)
			(await client.GetFromJsonAsync<DivisionDto>($"/api/app/division/{divisionId}"))!.Strength.ShouldBe(50);
	}

	[Fact]
	public async Task Division_room_bookings_follow_shift_times_within_the_academic_year()
	{
		using var client = factory.CreateClient();
		await factory.SeedStageAsync();
		var morning = await CreateShiftAsync(client, "Morning", "07:00", "12:00");
		var afternoon = await CreateShiftAsync(client, "Afternoon", "12:00", "17:30");
		var overlapping = await CreateShiftAsync(client, "Overlapping", "11:30", "13:00");
		var branch = await factory.SeedBranchAsync(morning);
		var anotherYear = await factory.SeedBranchAsync(morning);
		await factory.SetScopeAsync(null);
		var room = await factory.SeedRoomAsync("Capacity classroom");
		var assignment = new { name = "Room owner", strength = 99, standardId = branch.StandardId, roomNumber = room.ToString() };
		var response = await client.PostAsJsonAsync("/api/app/division", assignment);
		response.EnsureSuccessStatusCode();
		var owner = (await response.Content.ReadFromJsonAsync<DivisionDto>())!;
		owner.Strength.ShouldBe(20);

		async Task<Guid> CreateClassAsync(string name, Guid? shiftId)
		{
			using var created = await client.PostAsJsonAsync("/api/app/standard", new {
				name, ageLowerLimit = 7, educationMediumStageId = branch.StageId, shiftId });
			created.EnsureSuccessStatusCode();
			return (await created.Content.ReadFromJsonAsync<Identifier>())!.Id;
		}

		var afternoonClass = await CreateClassAsync("Class 2", afternoon);
		var overlappingClass = await CreateClassAsync("Class 3", overlapping);
		var noShiftClass = await CreateClassAsync("Class 4", null);
		async Task SetRoomAsync(Guid standardId, HttpStatusCode expected)
		{
			using var result = await client.PostAsJsonAsync("/api/app/division", assignment with { standardId = standardId, name = "New occupant" });
			result.StatusCode.ShouldBe(expected, await result.Content.ReadAsStringAsync());
		}
		await SetRoomAsync(afternoonClass, HttpStatusCode.OK);
		await SetRoomAsync(overlappingClass, HttpStatusCode.Conflict);
		await SetRoomAsync(branch.StandardId, HttpStatusCode.Conflict);
		await SetRoomAsync(noShiftClass, HttpStatusCode.BadRequest);
		var rejectedEdit = await client.PutAsJsonAsync($"/api/app/division/{branch.DivisionId}", assignment with { name = "A" });
		rejectedEdit.StatusCode.ShouldBe(HttpStatusCode.Conflict, await rejectedEdit.Content.ReadAsStringAsync());
		(await rejectedEdit.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>())!.Detail
			.ShouldBe("Room already booked for Room owner in Morning");
		(await client.GetFromJsonAsync<DivisionDto>($"/api/app/division/{branch.DivisionId}"))!.Strength.ShouldBe(40);

		var lookup = $"/api/app/room?filter=Capacity%20classroom&divisionStandardId={branch.StandardId}";
		var booked = (await client.GetFromJsonAsync<PagedResultDto<JsonElement>>(lookup))!.Items.Single();
		booked.GetProperty("divisionBookingConflict").GetString().ShouldBe("Room already booked for Room owner in Morning");
		var availableToOwner = (await client.GetFromJsonAsync<PagedResultDto<JsonElement>>($"{lookup}&divisionId={owner.Id}"))!.Items.Single();
		availableToOwner.GetProperty("id").GetGuid().ShouldBe(room);
		availableToOwner.TryGetProperty("divisionBookingConflict", out _).ShouldBeFalse();
		(await client.GetFromJsonAsync<PagedResultDto<RoomDto>>(
			$"/api/app/room?divisionStandardId={noShiftClass}"))!.TotalCount.ShouldBe(0);

		await factory.SetScopeAsync(branch);
		var hidden = (await client.GetFromJsonAsync<PagedResultDto<JsonElement>>(lookup))!.Items.Single();
		hidden.GetProperty("divisionBookingConflict").GetString().ShouldBe("Room already booked for another division");
		var scopedRoom = (await client.GetFromJsonAsync<RoomDto>($"/api/app/room/{room}"))!;
		scopedRoom.AssignedDivisions.ShouldNotContain(division => division.DivisionId == owner.Id);
		await factory.SetScopeAsync(null);

		var availability = "/api/academics/timetable/room-availability?date=2026-12-07&weeklyTimetableDay=Monday&includeOccupied=true";
		var assignedToAfternoon = (await client.GetFromJsonAsync<PagedResultDto<DivisionDto>>("/api/app/division?maxResultCount=1000"))!
			.Items.Single(division => division.StandardId == afternoonClass);
		var afternoonPeriod = await client.GetFromJsonAsync<List<RoomAvailabilityDto>>(
			$"{availability}&standardId={afternoonClass}&divisionId={assignedToAfternoon.Id}&startTime=12:00:00&endTime=13:00:00");
		afternoonPeriod!.Single(row => row.RoomId == room).Status.ShouldBe("available");
		var morningPeriod = await client.GetFromJsonAsync<List<RoomAvailabilityDto>>(
			$"{availability}&standardId={branch.StandardId}&divisionId={owner.Id}&startTime=11:00:00&endTime=12:00:00");
		morningPeriod!.Single(row => row.RoomId == room).Status.ShouldBe("available");
		var sharedRoomRecord = await client.GetFromJsonAsync<RoomDto>($"/api/app/room/{room}");
		sharedRoomRecord!.Id.ShouldBe(room);

		var rejectedTiming = await client.PutAsJsonAsync($"/api/app/shift-management/{afternoon}", new {
			shiftName = "Afternoon", startTime = "11:59:00", endTime = "17:30:00" });
		rejectedTiming.StatusCode.ShouldBe(HttpStatusCode.Conflict, await rejectedTiming.Content.ReadAsStringAsync());
		(await rejectedTiming.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>())!.Detail
			.ShouldBe("Room already booked for Room owner in Morning");

		var rejectedClass = await client.PutAsJsonAsync($"/api/app/standard/{afternoonClass}", new {
			name = "Class 2", ageLowerLimit = 7, educationMediumStageId = branch.StageId, shiftId = overlapping });
		rejectedClass.StatusCode.ShouldBe(HttpStatusCode.Conflict, await rejectedClass.Content.ReadAsStringAsync());
		(await client.GetFromJsonAsync<StandardDto>($"/api/app/standard/{afternoonClass}"))!.ShiftId.ShouldBe(afternoon);
		(await client.GetFromJsonAsync<ShiftManagementDto>($"/api/app/shift-management/{afternoon}"))!.StartTime.ShouldBe(new TimeOnly(12, 0));

		var edited = await client.PutAsJsonAsync($"/api/app/division/{owner.Id}", assignment with { name = "Renamed room owner", strength = 35 });
		edited.EnsureSuccessStatusCode();
		(await edited.Content.ReadFromJsonAsync<DivisionDto>())!.Strength.ShouldBe(35);
		var updatedRoom = (await client.GetFromJsonAsync<RoomDto>($"/api/app/room/{room}"))!;
		updatedRoom.Capacity.ShouldBe(20);
		updatedRoom.AssignedDivisions.Single(division => division.DivisionId == owner.Id).Strength.ShouldBe(35);
		var roomList = (await client.GetFromJsonAsync<PagedResultDto<RoomDto>>("/api/app/room?filter=Capacity%20classroom"))!;
		roomList.Items.Single().AssignedDivisions.Single(division => division.DivisionId == owner.Id).Strength.ShouldBe(35);
		var updatedDivision = (await client.GetFromJsonAsync<DivisionDto>($"/api/app/division/{owner.Id}"))!;
		updatedDivision.RoomId.ShouldBe(room.ToString());
		using var reduced = await client.PutAsJsonAsync($"/api/app/division/{owner.Id}", assignment with { name = "Renamed room owner", strength = 15 });
		reduced.EnsureSuccessStatusCode();
		(await client.GetFromJsonAsync<RoomDto>($"/api/app/room/{room}"))!.AssignedDivisions.Single(division => division.DivisionId == owner.Id).Strength.ShouldBe(15);
		(await client.PostAsJsonAsync("/api/app/division", assignment with { standardId = anotherYear.StandardId })).EnsureSuccessStatusCode();
	}

	[Fact]
	public async Task Foreign_room_reassignment_is_rejected_and_preserves_the_current_division_room()
	{
		using var client = factory.CreateClient();
		await factory.SeedStageAsync();
		var branch = await factory.SeedBranchAsync(await CreateShiftAsync(client, "Foreign room test shift", "07:00", "12:00"));
		await factory.SetScopeAsync(null);
		var room = await factory.SeedRoomAsync("Owned classroom");
		var foreign = await factory.SeedRoomAsync("Foreign classroom", true);
		var created = await client.PostAsJsonAsync("/api/app/division", new { name = "Room test", strength = 20, standardId = branch.StandardId, roomNumber = room.ToString() });
		created.EnsureSuccessStatusCode();
		var division = (await created.Content.ReadFromJsonAsync<DivisionDto>())!;
		var response = await client.PutAsJsonAsync($"/api/app/division/{division.Id}", new {
			name = "Room test", strength = 20, standardId = branch.StandardId, roomNumber = foreign.ToString() });
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await client.GetFromJsonAsync<DivisionDto>($"/api/app/division/{division.Id}"))!.RoomId.ShouldBe(room.ToString());
	}

	private static async Task<Guid> CreateShiftAsync(System.Net.Http.HttpClient client, string shiftName, string start, string end)
	{
		using var response = await client.PostAsJsonAsync("/api/app/shift-management", new {
			shiftName, startTime = start + ":00", endTime = end + ":00" });
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<ShiftManagementDto>())!.Id;
	}

	[Fact]
	public async Task Ambiguous_legacy_room_names_remain_unresolved_without_crashing_the_division_save()
	{
		using var client = factory.CreateClient();
		var branch = await factory.SeedBranchAsync();
		await factory.SetScopeAsync(null);
		await factory.SeedRoomAsync(" Legacy room ");
		await factory.SeedRoomAsync("Legacy room");
		var response = await client.PostAsJsonAsync("/api/app/division", new {
			name = "Legacy test", strength = 20, standardId = branch.StandardId, roomNumber = "Legacy room" });
		response.EnsureSuccessStatusCode();
		(await response.Content.ReadFromJsonAsync<DivisionDto>())!.RoomId.ShouldBe("Legacy room");
	}
	[Fact]
	public async Task Descendant_only_scope_is_applied_before_paging_at_every_hierarchy_level()
	{
		using var client = factory.CreateClient();
		var hidden = await factory.SeedBranchAsync();
		var allowed = await factory.SeedBranchAsync();
		await factory.SetScopeAsync(allowed);
		var targets = new Dictionary<string, Guid> {
			["education-board"] = allowed.BoardId, ["education-medium"] = allowed.MediumId,
			["education-medium-stage"] = allowed.StageId, ["division"] = allowed.DivisionId };
		foreach (var (route, expected) in targets)
		{
			var response = await client.GetAsync($"/api/app/{route}?MaxResultCount=1&Sorting=CreationTime");
			response.EnsureSuccessStatusCode();
			var page = (await response.Content.ReadFromJsonAsync<PagedResultDto<Identifier>>())!;
			page.TotalCount.ShouldBe(1, route);
			page.Items.Select(x => x.Id).ShouldBe([expected], route);
		}
		var hiddenTargets = new Dictionary<string, Guid> {
			["education-board"] = hidden.BoardId, ["education-medium"] = hidden.MediumId,
			["education-medium-stage"] = hidden.StageId, ["division"] = hidden.DivisionId };
		foreach (var (route, id) in hiddenTargets)
			(await client.GetAsync($"/api/app/{route}/{id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden, route);
	}

	[Fact]
	public async Task Tenant_wide_board_total_is_not_replaced_by_the_page_size()
	{
		using var client = factory.CreateClient();
		await factory.SeedBranchAsync();
		await factory.SeedBranchAsync();
		await factory.SetScopeAsync(null);
		var all = (await client.GetFromJsonAsync<PagedResultDto<EducationBoardDto>>("/api/app/education-board?MaxResultCount=1000"))!;
		var page = (await client.GetFromJsonAsync<PagedResultDto<EducationBoardDto>>("/api/app/education-board?MaxResultCount=1"))!;
		page.Items.Count.ShouldBe(1);
		page.TotalCount.ShouldBe(all.Items.Count);
		page.TotalCount.ShouldBeGreaterThan(1);
	}

	[Fact]
	public async Task Selected_year_hierarchy_is_complete_scoped_and_excludes_other_years()
	{
		using var client = factory.CreateClient();
		var other = await factory.SeedBranchAsync();
		var allowed = await factory.SeedBranchAsync();
		await factory.SetScopeAsync(allowed);
		factory.Commands.Clear();
		var response = await client.GetAsync($"/api/app/education-board/hierarchy?academicYearId={allowed.YearId}");
		response.EnsureSuccessStatusCode();
		var tree = (await response.Content.ReadFromJsonAsync<ListResultDto<EducationBoardDto>>())!;
		tree.Items.Select(x => x.Id).ShouldBe([allowed.BoardId]);
		tree.Items.Single().EducationMediums.Single().EducationMediumStages.Single().Standards.Single()
			.Divisions.Select(x => x.Id).ShouldBe([allowed.DivisionId]);
		factory.Commands.ShouldNotContain(sql => sql.Contains("\"BannerPicture\"", StringComparison.Ordinal));
		var hidden = (await client.GetFromJsonAsync<ListResultDto<EducationBoardDto>>(
			$"/api/app/education-board/hierarchy?academicYearId={other.YearId}"))!;
		hidden.Items.ShouldBeEmpty();
	}
}
