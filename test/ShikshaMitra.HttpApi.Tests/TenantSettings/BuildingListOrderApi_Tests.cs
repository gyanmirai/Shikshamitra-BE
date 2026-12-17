using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class BuildingListOrderApi_Tests(RoomTransportTestFactory factory) : IClassFixture<RoomTransportTestFactory>
{
	[Fact]
	public async Task Buildings_are_listed_by_creation_time_then_id()
	{
		var tenantId = Guid.NewGuid();
		var seed = await factory.SeedAsync(tenantId);
		var expectedOrder = await SetCreationTimesAsync(tenantId, seed.BuildingId);

		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenantId.ToString());
		var result = await client.GetFromJsonAsync<List<BuildingDto>>("/api/institute-setup/buildings");
		result!.Select(building => building.Id).ShouldBe(expectedOrder);
	}

	private async Task<Guid[]> SetCreationTimesAsync(Guid tenantId, Guid existingBuildingId)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var repository = scope.ServiceProvider.GetRequiredService<IRepository<Building, Guid>>();
		var floors = scope.ServiceProvider.GetRequiredService<IRepository<Floor, Guid>>();
		var lab = await repository.InsertAsync(new Building { BuildingName = "Lab", TotalFloors = 1 });
		var library = await repository.InsertAsync(new Building { BuildingName = "Library", TotalFloors = 1 });
		await floors.InsertAsync(new Floor { BuildingId = lab.Id, FloorName = "Ground", FloorNo = 0, TotalRoom = 10 });
		await floors.InsertAsync(new Floor { BuildingId = library.Id, FloorName = "Ground", FloorNo = 0, TotalRoom = 10 });
		var buildings = new[]
		{
			await repository.GetAsync(existingBuildingId),
			lab,
			library
		}.OrderBy(building => building.Id).ToArray();

		var createdAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		buildings[2].CreationTime = createdAt;
		buildings[0].CreationTime = createdAt.AddDays(1);
		buildings[1].CreationTime = createdAt.AddDays(1);
		await unit.CompleteAsync();
		return [buildings[2].Id, buildings[0].Id, buildings[1].Id];
	}
}
