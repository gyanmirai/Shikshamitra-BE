using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class RoomZeroLayoutApi_Tests(RoomTransportTestFactory factory) : IClassFixture<RoomTransportTestFactory>
{
	private const string Url = "/api/institute-setup/rooms";
	private const string EditorReadUrl = "/api/app/room";
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public async Task Editing_legacy_room_metadata_preserves_rectangular_seating(bool multipart, bool storedEmptyColumns)
	{
		var tenant = Guid.NewGuid();
		var input = await factory.SeedAsync(tenant);
		var id = await SeedLegacyRoomAsync(tenant, input, storedEmptyColumns);
		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant.ToString());

		var page = (await client.GetFromJsonAsync<PagedResultDto<RoomDto>>(EditorReadUrl, Json))!;
		var listed = page.Items.Single(room => room.Id == id);
		var detail = (await client.GetFromJsonAsync<RoomDto>($"{EditorReadUrl}/{id}", Json))!;
		// The editor restores rectangular rows only when no saved array exists.
		input.ColumnRows = listed.ColumnRows ?? Enumerable.Repeat(listed.BenchesPerRow, listed.BenchesPerColumn).ToArray();
		input.BenchesPerColumn = input.ColumnRows.Length;
		input.BenchesPerRow = input.ColumnRows.DefaultIfEmpty().Max();
		input.TotalBenches = input.ColumnRows.Sum();
		input.BenchCapacity = listed.BenchCapacity;
		input.Capacity = input.TotalBenches * input.BenchCapacity;
		input.RoomName = "Renamed legacy room";
		using var body = Body(input, multipart);
		using var update = await client.PutAsync($"{Url}/{id}", body);
		update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
		var saved = (await client.GetFromJsonAsync<RoomDto>($"{Url}/{id}", Json))!;

		saved.RoomName.ShouldBe(input.RoomName);
		saved.Capacity.ShouldBe(12);
		saved.TotalBenches.ShouldBe(6);
		saved.ColumnRows.ShouldBe([3, 3]);
		listed.ColumnRows.ShouldBeNull();
		detail.ColumnRows.ShouldBeNull();
	}

	[Fact]
	public async Task Rectangular_writes_without_column_rows_retain_legacy_seating()
	{
		var tenant = Guid.NewGuid();
		var input = await factory.SeedAsync(tenant);
		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant.ToString());
		input.ColumnRows = null;
		input.BenchesPerColumn = 2;
		input.BenchesPerRow = 3;
		input.TotalBenches = 6;
		input.BenchCapacity = 2;
		input.Capacity = 12;

		using var create = await client.PostAsJsonAsync(Url, input, Json);
		create.StatusCode.ShouldBe(HttpStatusCode.Created, await create.Content.ReadAsStringAsync());
		var room = (await create.Content.ReadFromJsonAsync<RoomDto>(Json))!;
		room.ColumnRows.ShouldBeNull();
		room.Capacity.ShouldBe(12);

		input.RoomName = "Renamed rectangular room";
		using var update = await client.PutAsJsonAsync($"{Url}/{room.Id}", input, Json);
		update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
		var saved = (await client.GetFromJsonAsync<RoomDto>($"{Url}/{room.Id}", Json))!;
		saved.RoomName.ShouldBe(input.RoomName);
		saved.ColumnRows.ShouldBeNull();
		saved.TotalBenches.ShouldBe(6);
		saved.Capacity.ShouldBe(12);
	}

	private async Task<Guid> SeedLegacyRoomAsync(Guid tenant, CreateUpdateRoomDto input, bool storedEmptyColumns)
	{
		using var scope = factory.Services.CreateScope();
		using var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var room = await scope.ServiceProvider.GetRequiredService<IRepository<Room, Guid>>().InsertAsync(new Room
		{
			TenantId = tenant,
			RoomName = "Legacy room",
			BuildingId = input.BuildingId,
			FloorId = input.FloorId,
			RoomTypeId = input.RoomTypeId,
			ColumnRows = storedEmptyColumns ? [] : null,
			BenchesPerColumn = 2,
			BenchesPerRow = 3,
			BenchCapacity = 2,
			TotalBenches = 6,
			Capacity = 12
		});
		await unit.CompleteAsync();
		return room.Id;
	}

	[Theory]
	[InlineData(false, true)]
	[InlineData(false, false)]
	[InlineData(true, true)]
	[InlineData(true, false)]
	public async Task Zero_layout_values_roundtrip_and_restore_through_create_and_update(bool multipart, bool zeroColumns)
	{
		var tenant = Guid.NewGuid();
		var input = await factory.SeedAsync(tenant);
		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant.ToString());
		input.ColumnRows = zeroColumns ? [] : [2, 3];
		input.BenchesPerColumn = zeroColumns ? 0 : 2;
		input.BenchCapacity = zeroColumns ? 2 : 0;
		input.TotalBenches = 0;
		input.Capacity = 0;
		using var createBody = Body(input, multipart);
		var create = await client.PostAsync(Url, createBody);
		create.StatusCode.ShouldBe(HttpStatusCode.Created, await create.Content.ReadAsStringAsync());
		var room = (await create.Content.ReadFromJsonAsync<RoomDto>(Json))!;
		var saved = (await client.GetFromJsonAsync<RoomDto>($"{Url}/{room.Id}", Json))!;
		saved.ColumnRows.ShouldBe(input.ColumnRows);
		saved.BenchesPerColumn.ShouldBe(input.BenchesPerColumn);
		saved.BenchesPerRow.ShouldBe(zeroColumns ? 0 : 3);
		saved.BenchCapacity.ShouldBe(input.BenchCapacity);
		saved.TotalBenches.ShouldBe(0);
		saved.Capacity.ShouldBe(0);

		input.ColumnRows = [2, 3];
		input.BenchCapacity = 2;
		input.Capacity = 10;
		using var restoreBody = Body(input, multipart);
		var restore = await client.PutAsync($"{Url}/{room.Id}", restoreBody);
		restore.StatusCode.ShouldBe(HttpStatusCode.OK, await restore.Content.ReadAsStringAsync());
		saved = (await client.GetFromJsonAsync<RoomDto>($"{Url}/{room.Id}", Json))!;
		saved.TotalBenches.ShouldBe(5);
		saved.Capacity.ShouldBe(10);

		input.ColumnRows = zeroColumns ? [] : [2, 3];
		input.BenchCapacity = zeroColumns ? 2 : 0;
		input.Capacity = 0;
		using var zeroBody = Body(input, multipart);
		var update = await client.PutAsync($"{Url}/{room.Id}", zeroBody);
		update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
		saved = (await client.GetFromJsonAsync<RoomDto>($"{Url}/{room.Id}", Json))!;
		saved.ColumnRows.ShouldBe(input.ColumnRows);
		saved.TotalBenches.ShouldBe(0);
		saved.Capacity.ShouldBe(0);
	}

	private static HttpContent Body(CreateUpdateRoomDto input, bool multipart)
	{
		if (!multipart) return JsonContent.Create(input, options: Json);
		var body = new MultipartFormDataContent();
		body.Add(new StringContent(JsonSerializer.Serialize(input, Json)), "input");
		return body;
	}
}
