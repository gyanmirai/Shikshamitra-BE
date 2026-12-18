using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class RoomTransportApi_Tests(RoomTransportTestFactory factory) : IClassFixture<RoomTransportTestFactory>
{
	private const string Url = "/api/institute-setup/rooms";
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
	private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aRZkAAAAASUVORK5CYII=");
	private static readonly byte[] Jpg = [255, 216, 255, 224, 0, 0, 0, 0, 0, 0, 0, 0];

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Duplicate_room_names_return_a_conflict_and_keep_saved_rooms(bool multipart)
	{
		var (client, input) = await ClientAsync();
		using var owner = client;
		input.RoomName = "Lab 310";
		using var created = await owner.PostAsJsonAsync(Url, input, Json);
		created.StatusCode.ShouldBe(HttpStatusCode.Created);
		var first = (await created.Content.ReadFromJsonAsync<RoomDto>(Json))!;

		foreach (var duplicateName in new[] { "Lab 310", "  lab 310  " })
		{
			input.RoomName = duplicateName;
			using var duplicate = multipart
				? await owner.PostAsync(Url, Form(input))
				: await owner.PostAsJsonAsync(Url, input, Json);
			duplicate.StatusCode.ShouldBe(HttpStatusCode.Conflict, await duplicate.Content.ReadAsStringAsync());
			using var problem = JsonDocument.Parse(await duplicate.Content.ReadAsStringAsync());
			problem.RootElement.GetProperty("errorCode").GetString().ShouldBe("ShikshaMitra.TenantSettings:DuplicateRoomName");
			problem.RootElement.GetProperty("detail").GetString().ShouldBe($"Room '{duplicateName.Trim()}' already exists in this building. Enter a different room name or number.");
		}

		input.RoomName = "Lab 311";
		using var secondResponse = await owner.PostAsJsonAsync(Url, input, Json);
		secondResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
		var second = (await secondResponse.Content.ReadFromJsonAsync<RoomDto>(Json))!;
		input.RoomName = "lab 310";
		using var rename = multipart
			? await owner.PutAsync($"{Url}/{second.Id}", Form(input))
			: await owner.PutAsJsonAsync($"{Url}/{second.Id}", input, Json);
		rename.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await owner.GetFromJsonAsync<RoomDto>($"{Url}/{second.Id}", Json))!.RoomName.ShouldBe("Lab 311");

		using var selfEdit = await owner.PutAsJsonAsync($"{Url}/{first.Id}", input, Json);
		selfEdit.StatusCode.ShouldBe(HttpStatusCode.OK);
		var page = (await owner.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<RoomDto>>(Url, Json))!;
		page.TotalCount.ShouldBe(2);
	}

	[Theory]
	[InlineData("detail")]
	[InlineData("list")]
	[InlineData("search")]
	[InlineData("column filter")]
	public async Task Reads_keep_legacy_rooms_without_exposing_foreign_floor_names(string read)
	{
		var (client, input) = await ClientAsync();
		using var owner = client;
		var (other, foreignInput) = await ClientAsync();
		using var foreign = other;
		using var foreignSaved = await foreign.PostAsJsonAsync(Url, foreignInput, Json);
		foreignSaved.StatusCode.ShouldBe(HttpStatusCode.Created);
		var foreignRoom = (await foreignSaved.Content.ReadFromJsonAsync<RoomDto>(Json))!;
		using var ownSaved = await owner.PostAsJsonAsync(Url, input, Json);
		ownSaved.StatusCode.ShouldBe(HttpStatusCode.Created);
		var ownRoom = (await ownSaved.Content.ReadFromJsonAsync<RoomDto>(Json))!;
		var tenantId = Guid.Parse(owner.DefaultRequestHeaders.GetValues(TestAuthHandler.TestTenantIdHeader).Single());
		using (var scope = factory.Services.CreateScope())
		{
			using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var legacyRoom = await db.Set<Room>().SingleAsync(room => room.Id == ownRoom.Id);
			legacyRoom.BuildingId = foreignInput.BuildingId;
			legacyRoom.FloorId = foreignInput.FloorId;
			await unit.CompleteAsync();
		}
		owner.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.InstituteSetup.RoomManagement.View);

		(await foreign.GetFromJsonAsync<RoomDto>($"{Url}/{foreignRoom.Id}", Json))!.FloorName.ShouldBe("Ground");
		(await owner.GetAsync($"{Url}/{foreignRoom.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		if (read == "detail")
		{
			var detail = (await owner.GetFromJsonAsync<RoomDto>($"{Url}/{ownRoom.Id}", Json))!;
			detail.FloorName.ShouldBeNull();
			detail.BuildingName.ShouldBeNull();
			return;
		}
		var column = Uri.EscapeDataString("[{\"column\":\"floorName\",\"type\":\"equals\",\"value\":\"Ground\"}]");
		var request = read switch { "search" => $"{Url}?filter=Ground", "column filter" => $"{Url}?columnFilters={column}", _ => Url };
		var page = (await owner.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<RoomDto>>(request, Json))!;
		page.TotalCount.ShouldBe(read == "list" ? 1 : 0);
		if (read == "list")
		{
			var row = page.Items.Single();
			row.Id.ShouldBe(ownRoom.Id);
			row.FloorName.ShouldBeNull();
			row.BuildingName.ShouldBeNull();
		}
	}

	[Fact]
	public async Task Column_filters_combine_OR_within_a_column_AND_across_columns_before_count_and_paging()
	{
		var (client, input) = await ClientAsync();
		using var owner = client;
		foreach (var (name, rows) in new[] { ("Alpha", 2), ("Beta", 4), ("Gamma", 6) })
		{
			input.RoomName = name;
			input.ColumnRows = [rows];
			(await owner.PostAsJsonAsync(Url, input, Json)).StatusCode.ShouldBe(HttpStatusCode.Created);
		}
		var filters = Uri.EscapeDataString("[{\"column\":\"roomName\",\"type\":\"startsWith\",\"value\":\"AL\"},{\"column\":\"roomName\",\"type\":\"equals\",\"value\":\"gamma\"},{\"column\":\"capacity\",\"type\":\"between\",\"value\":{\"min\":6,\"max\":15}}]");
		var result = (await owner.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<RoomDto>>(
			$"{Url}?columnFilters={filters}&maxResultCount=1&sorting=roomName%20asc", Json))!;
		result.TotalCount.ShouldBe(1);
		result.Items.Single().RoomName.ShouldBe("Gamma");
		var malformed = Uri.EscapeDataString("[{\"column\":\"roomName\",\"type\":\"execute\",\"value\":\"x\"}]");
		(await owner.GetAsync($"{Url}?columnFilters={malformed}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	public async Task Feature_filters_match_the_case_insensitive_displayed_comma_joined_names()
	{
		var (client, input) = await ClientAsync();
		using var owner = client;
		(await owner.PostAsJsonAsync(Url + "/features", new { name = "Projector" }, Json)).EnsureSuccessStatusCode();
		(await owner.PostAsJsonAsync(Url + "/features", new { name = "Air conditioner" }, Json)).EnsureSuccessStatusCode();
		input.Features = ["Projector", "Air conditioner"];
		(await owner.PostAsJsonAsync(Url, input, Json)).StatusCode.ShouldBe(HttpStatusCode.Created);
		input.RoomName = "Other";
		input.Features = [];
		(await owner.PostAsJsonAsync(Url, input, Json)).StatusCode.ShouldBe(HttpStatusCode.Created);
		var filters = Uri.EscapeDataString("[{\"column\":\"features\",\"type\":\"contains\",\"value\":\"TOR, AIR\"}]");
		var result = (await owner.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<RoomDto>>(
			$"{Url}?columnFilters={filters}&maxResultCount=1", Json))!;
		result.TotalCount.ShouldBe(1);
		result.Items.Single().RoomName.ShouldBe("Transport room");
	}

	[Fact]
	public async Task Feature_edits_update_room_assignments_and_only_unused_features_can_be_deleted()
	{
		var (client, input) = await ClientAsync();
		using var owner = client;
		var catalogue = Url + "/features";
		using var created = await owner.PostAsJsonAsync(catalogue, new { name = "Document camera" }, Json);
		var feature = (await created.Content.ReadFromJsonAsync<RoomFeatureDto>(Json))!;
		var featureUrl = $"{catalogue}/{feature.Id}";
		(await owner.PostAsJsonAsync(catalogue, new { name = "Microphone" }, Json)).EnsureSuccessStatusCode();
		using var duplicate = await owner.PutAsJsonAsync(featureUrl, new { name = "microphone" }, Json);
		(await duplicate.Content.ReadAsStringAsync()).ShouldContain("DuplicateRoomFeature");
		input.Features = [feature.Name];
		using var saved = await owner.PostAsJsonAsync(Url, input, Json);
		saved.StatusCode.ShouldBe(HttpStatusCode.Created);
		var room = (await saved.Content.ReadFromJsonAsync<RoomDto>(Json))!;

		(await owner.PutAsJsonAsync(featureUrl, new { name = "Teaching camera" }, Json))
			.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await owner.GetFromJsonAsync<RoomDto>($"{Url}/{room.Id}", Json))!.Features.ShouldBe(["Teaching camera"]);
		var blocked = await owner.DeleteAsync(featureUrl);
		(await blocked.Content.ReadAsStringAsync()).ShouldContain("RoomFeatureInUse");

		input.Features = [];
		(await owner.PutAsJsonAsync($"{Url}/{room.Id}", input, Json)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await owner.DeleteAsync(featureUrl)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
		(await owner.GetFromJsonAsync<Volo.Abp.Application.Dtos.ListResultDto<RoomFeatureDto>>(catalogue, Json))!
			.Items.ShouldNotContain(item => item.Id == feature.Id);
		(await owner.PostAsJsonAsync(catalogue, new { name = "Teaching camera" }, Json)).EnsureSuccessStatusCode();
	}

	[Fact]
	public async Task Feature_writes_require_room_permissions_and_tenant_ownership()
	{
		var (client, _) = await ClientAsync();
		using var owner = client;
		var catalogue = Url + "/features";
		using var created = await owner.PostAsJsonAsync(catalogue, new { name = "Document camera" }, Json);
		var feature = (await created.Content.ReadFromJsonAsync<RoomFeatureDto>(Json))!;
		var featureUrl = $"{catalogue}/{feature.Id}";
		var (other, _) = await ClientAsync();
		using var foreign = other;
		(await foreign.PutAsJsonAsync(featureUrl, new { name = "Teaching camera" }, Json))
			.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await foreign.DeleteAsync(featureUrl)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		owner.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.InstituteSetup.RoomManagement.View);
		(await owner.PutAsJsonAsync(featureUrl, new { name = "Teaching camera" }, Json))
			.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await owner.DeleteAsync(featureUrl)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task Multipart_room_and_image_save_together_and_binary_reads_preserve_content_type()
	{
		var (client, input) = await ClientAsync();
		using var owner = client;
		using var create = Form(input, Png);
		var response = await owner.PostAsync(Url, create);
		response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
		var room = (await response.Content.ReadFromJsonAsync<RoomDto>(Json))!;
		room.HasImage.ShouldBeTrue();
		var image = await owner.GetAsync($"{Url}/{room.Id}/image/file");
		image.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await image.Content.ReadAsByteArrayAsync()).ShouldBe(Png);
		image.Content.Headers.ContentType!.MediaType.ShouldBe("image/png");
		image.Headers.CacheControl!.NoStore.ShouldBeTrue();
		image.Headers.GetValues("X-Content-Type-Options").Single().ShouldBe("nosniff");
		(await owner.GetFromJsonAsync<RoomImageDto>($"{Url}/{room.Id}/image", Json))!.Content.ShouldBe(Png);
		input.RoomName = "Renamed room";
		using var preserve = Form(input);
		(await owner.PutAsync($"{Url}/{room.Id}", preserve)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await owner.GetByteArrayAsync($"{Url}/{room.Id}/image/file")).ShouldBe(Png);
		using var replace = Form(input, Jpg, "room.jpg");
		(await owner.PutAsync($"{Url}/{room.Id}", replace)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await owner.GetAsync($"{Url}/{room.Id}/image/file")).Content.Headers.ContentType!.MediaType.ShouldBe("image/jpeg");
		input.RemoveImage = true;
		using var remove = Form(input);
		(await owner.PutAsync($"{Url}/{room.Id}", remove)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await owner.GetAsync($"{Url}/{room.Id}/image/file")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
		input.RemoveImage = false;
		input.RoomName = "Second room";
		(await owner.PostAsJsonAsync(Url, input, Json)).StatusCode.ShouldBe(HttpStatusCode.Created);
	}

	[Fact]
	public async Task Failed_room_update_rolls_back_the_new_blob_and_keeps_the_existing_image()
	{
		var (client, input) = await ClientAsync();
		using var owner = client;
		using var create = Form(input, Png);
		var saved = await owner.PostAsync(Url, create);
		saved.StatusCode.ShouldBe(HttpStatusCode.Created, await saved.Content.ReadAsStringAsync());
		var room = (await saved.Content.ReadFromJsonAsync<RoomDto>(Json))!;
		input.RoomName = "rollback-failure";
		using var update = Form(input, Jpg, "room.jpg");
		(await owner.PutAsync($"{Url}/{room.Id}", update)).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
		(await owner.GetFromJsonAsync<RoomDto>($"{Url}/{room.Id}", Json))!.RoomName.ShouldBe("Transport room");
		(await owner.GetByteArrayAsync($"{Url}/{room.Id}/image/file")).ShouldBe(Png);
		(await factory.BlobCountAsync(input.BuildingId)).ShouldBe(1);
	}

	[Theory]
	[InlineData("malformed")]
	[InlineData("signature")]
	[InlineData("oversize")]
	[InlineData("embedded-image")]
	public async Task Invalid_multipart_input_is_rejected_without_persisting_a_room(string failure)
	{
		var (client, input) = await ClientAsync();
		using var owner = client;
		using var form = failure is "malformed" or "embedded-image" ? new MultipartFormDataContent() : Form(input,
			failure == "oversize" ? new byte[5 * 1024 * 1024 + 1] : failure == "signature" ? [1, 2, 3, 4] : null);
		if (failure == "malformed") form.Add(new StringContent("{"), "input");
		if (failure == "embedded-image")
		{
			input.Image = new RoomImageInput { FileName = "room.png", Content = Png };
			form.Add(new StringContent(JsonSerializer.Serialize(input, Json)), "input");
		}
		(await owner.PostAsync(Url, form)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await owner.GetFromJsonAsync<Volo.Abp.Application.Dtos.PagedResultDto<RoomDto>>(Url, Json))!.TotalCount.ShouldBe(0);
	}

	[Fact]
	public async Task Binary_image_route_enforces_authentication_permissions_and_tenant_ownership()
	{
		var (client, input) = await ClientAsync();
		using var owner = client;
		using var create = Form(input, Png);
		var saved = await owner.PostAsync(Url, create);
		saved.StatusCode.ShouldBe(HttpStatusCode.Created, await saved.Content.ReadAsStringAsync());
		var room = (await saved.Content.ReadFromJsonAsync<RoomDto>(Json))!;
		var (other, _) = await ClientAsync();
		using var foreign = other;
		(await foreign.GetAsync($"{Url}/{room.Id}/image/file")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		using var anonymous = factory.CreateClient();
		anonymous.DefaultRequestHeaders.Add("X-Skip-Auth", "true");
		(await anonymous.GetAsync($"{Url}/{room.Id}/image/file")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		owner.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.InstituteSetup.RoomManagement.Add);
		(await owner.GetAsync($"{Url}/{room.Id}/image/file")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task School_location_reads_the_tenant_address_and_isolates_pins_and_write_access()
	{
		const string url = "/api/transport/settings/school-location";
		var (client, _) = await ClientAsync();
		using var owner = client;
		var tenantId = Guid.Parse(owner.DefaultRequestHeaders.GetValues(TestAuthHandler.TestTenantIdHeader).Single());
		using (var scope = factory.Services.CreateScope())
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var repository = scope.ServiceProvider.GetRequiredService<ITenantRepository>();
			var tenant = await repository.GetAsync(tenantId);
			tenant.ExtraProperties["Address1"] = "Synthetic school road";
			tenant.ExtraProperties["PostalCode"] = "395001";
			await repository.UpdateAsync(tenant);
			await unit.CompleteAsync();
		}
		var view = ShikshaMitraSubmodulePermissions.Transport.Settings_SchoolLocation.View;
		var write = ShikshaMitraSubmodulePermissions.Transport.Settings_SchoolLocation.Add;
		owner.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, view);
		var initial = (await owner.GetFromJsonAsync<JsonElement>(url)).GetProperty("data");
		initial.GetProperty("address").GetProperty("address1").GetString().ShouldBe("Synthetic school road");
		initial.GetProperty("address").GetProperty("postalCode").GetString().ShouldBe("395001");
		(!initial.TryGetProperty("location", out var initialPin) || initialPin.ValueKind == JsonValueKind.Null).ShouldBeTrue();

		var pin = new { placeId = "synthetic-school", latitude = 21.17m, longitude = 72.83m };
		(await owner.PutAsJsonAsync(url, pin)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		owner.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		owner.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{view},{write}");
		(await owner.PutAsJsonAsync(url, new { pin.placeId, latitude = 91, pin.longitude }))
			.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await owner.PutAsJsonAsync(url, pin)).EnsureSuccessStatusCode();
		var saved = (await owner.GetFromJsonAsync<JsonElement>(url)).GetProperty("data");
		saved.GetProperty("location").GetProperty("latitude").GetDecimal().ShouldBe(pin.latitude);

		var (other, _) = await ClientAsync();
		using var foreign = other;
		foreign.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, view);
		var foreignSettings = (await foreign.GetFromJsonAsync<JsonElement>(url)).GetProperty("data");
		(!foreignSettings.TryGetProperty("location", out var foreignPin) || foreignPin.ValueKind == JsonValueKind.Null).ShouldBeTrue();
	}

	private async Task<(HttpClient Client, CreateUpdateRoomDto Input)> ClientAsync()
	{
		var tenant = Guid.NewGuid();
		var input = await factory.SeedAsync(tenant);
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant.ToString());
		return (client, input);
	}

	private static MultipartFormDataContent Form(CreateUpdateRoomDto input, byte[]? bytes = null, string name = "room.png")
	{
		var form = new MultipartFormDataContent();
		form.Add(new StringContent(JsonSerializer.Serialize(input, Json)), "input");
		if (bytes != null)
		{
			var image = new ByteArrayContent(bytes);
			image.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
			form.Add(image, "image", name);
		}
		return form;
	}
}

public class RoomTransportTestFactory : ShikshaMitraApiTestFactory
{
	protected override bool InitializeTestData => false;
	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureServices(services => services.Configure<AbpDbContextOptions>(options => options.PreConfigure(context =>
			context.DbContextOptions.AddInterceptors(new RoomSaveFailureInterceptor()))));
	}

	public async Task<CreateUpdateRoomDto> SeedAsync(Guid tenantId)
	{
		using var scope = Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		using (currentTenant.Change(null))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var tenant = await scope.ServiceProvider.GetRequiredService<ITenantManager>().CreateAsync("rooms-" + tenantId);
			typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tenantId);
			await scope.ServiceProvider.GetRequiredService<IRepository<Tenant, Guid>>().InsertAsync(tenant);
			await unit.CompleteAsync();
		}
		using (currentTenant.Change(tenantId))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var building = await scope.ServiceProvider.GetRequiredService<IRepository<Building, Guid>>().InsertAsync(
				new Building { BuildingName = "Transport block", TotalFloors = 1 }, true);
			var floor = await scope.ServiceProvider.GetRequiredService<IRepository<Floor, Guid>>().InsertAsync(
				new Floor { BuildingId = building.Id, FloorName = "Ground", FloorNo = 0, TotalRoom = 10 }, true);
			var type = await scope.ServiceProvider.GetRequiredService<IRepository<RoomType, Guid>>().InsertAsync(
				new RoomType { RoomTypeName = "Classroom", ShortName = "CR" }, true);
			await unit.CompleteAsync();
			return new() { RoomName = "Transport room", BuildingId = building.Id, FloorId = floor.Id,
				RoomTypeId = type.Id, Capacity = 4, BenchCapacity = 2, ColumnRows = [2] };
		}
	}

	public async Task<long> BlobCountAsync(Guid buildingId)
	{
		using var scope = Services.CreateScope();
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var tenantId = await db.Set<Building>().IgnoreQueryFilters().Where(x => x.Id == buildingId).Select(x => x.TenantId).SingleAsync();
		return await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS \"Value\" FROM \"AbpBlobs\" WHERE \"TenantId\" = {0}", tenantId!).SingleAsync();
	}
}

public class RoomSaveFailureInterceptor : SaveChangesInterceptor
{
	public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData,
		int result, CancellationToken cancellationToken = default)
	{
		if (eventData.Context?.ChangeTracker.Entries<Room>().Any(entry =>
			entry.Entity.RoomName == "rollback-failure"
			&& entry.Entity.ExtraProperties.TryGetValue("RoomImageContentType", out var type)
			&& type?.ToString() == "image/jpeg") == true)
			throw new InvalidOperationException("Synthetic room persistence failure.");
		return base.SavedChangesAsync(eventData, result, cancellationToken);
	}
}
