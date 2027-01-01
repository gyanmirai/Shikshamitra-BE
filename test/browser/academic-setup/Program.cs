using System.Net;
using System.Net.Http.Json;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;

await using var factory = new BrowserFactory();
using var client = factory.CreateClient();
var stageId = await factory.SeedStageAsync();
await factory.SetScopeAsync(null);
async Task SeedRoomWithLayoutAsync(string name, int capacity)
{
	var id = await factory.SeedRoomAsync(name, capacity: capacity);
	var room = (await client.GetFromJsonAsync<RoomDto>($"/api/app/room/{id}"))!;
	using var response = await client.PutAsJsonAsync($"/api/institute-setup/rooms/{id}", new CreateUpdateRoomDto
	{
		RoomName = room.RoomName, BuildingId = room.BuildingId, FloorId = room.FloorId,
		RoomTypeId = room.RoomTypeId, ColumnRows = [capacity], BenchCapacity = 1
	});
	response.EnsureSuccessStatusCode();
}
await SeedRoomWithLayoutAsync("B101", 25);
await SeedRoomWithLayoutAsync("B102", 32);
async Task<ShiftManagementDto> CreateShiftAsync(string shiftName, string startTime, string endTime)
{
	using var response = await client.PostAsJsonAsync("/api/app/shift-management", new { shiftName, startTime, endTime });
	response.EnsureSuccessStatusCode();
	return (await response.Content.ReadFromJsonAsync<ShiftManagementDto>())!;
}
var morning = await CreateShiftAsync("Morning", "07:00:00", "12:00:00");
var afternoon = await CreateShiftAsync("Afternoon", "12:30:00", "17:30:00");
var overlap = await CreateShiftAsync("Midday", "11:30:00", "13:00:00");
foreach (var (name, shiftId) in new (string, Guid?)[] {
	("Class 1", morning.Id), ("Class 3", afternoon.Id), ("Class 4", overlap.Id), ("Class 7", null) })
{
	using var response = await client.PostAsJsonAsync("/api/app/standard", new {
		name, ageLowerLimit = 6, educationMediumStageId = stageId, shiftId });
	response.EnsureSuccessStatusCode();
}
using var listener = new HttpListener();
listener.Prefixes.Add("http://127.0.0.1:4392/");
listener.Start();
Console.WriteLine("Academic Setup browser bridge ready: disposable SQLite, real ABP HTTP, synthetic authentication.");
while (true)
{
	var context = await listener.GetContextAsync();
	try
	{
		if (context.Request.RawUrl == "/fixture/context")
		{
			context.Response.ContentType = "application/json";
			await System.Text.Json.JsonSerializer.SerializeAsync(context.Response.OutputStream, new
			{
				stageId,
				afternoon = new { id = afternoon.Id, shiftName = afternoon.ShiftName, startTime = afternoon.StartTime, endTime = afternoon.EndTime }
			});
			context.Response.Close();
			continue;
		}
		using var request = new HttpRequestMessage(new HttpMethod(context.Request.HttpMethod), context.Request.RawUrl);
		if (context.Request.HasEntityBody)
		{
			using var reader = new StreamReader(context.Request.InputStream);
			request.Content = new StringContent(await reader.ReadToEndAsync(), System.Text.Encoding.UTF8, "application/json");
		}
		using var response = await client.SendAsync(request);
		context.Response.StatusCode = (int)response.StatusCode;
		context.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
		await context.Response.OutputStream.WriteAsync(await response.Content.ReadAsByteArrayAsync());
		context.Response.Close();
	}
	catch (Exception exception)
	{
		Console.WriteLine(exception.Message);
		context.Response.StatusCode = 500;
		context.Response.Close();
	}
}

class BrowserFactory : AcademicSetupPagingFactory
{
	protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		Microsoft.AspNetCore.Hosting.HostingAbstractionsWebHostBuilderExtensions.UseContentRoot(
			builder, Path.GetFullPath("src/ShikshaMitra.HttpApi.Host"));
	}
}
