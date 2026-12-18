using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Stop_Based_Pricing_Shares_The_Stop_Fare_And_Preserves_Earlier_Route_Rates()
	{
		const string stopPath = "/api/transport/stops";
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var yearId = await CreatePricingYearAsync();
		var mediumId = await CreateSharedStopFareMediumAsync(yearId);
		var medium = $"?academicMediumId={mediumId}";
		var stop = (await CreateStopAsync(mediumId, UniqueName("Shared stop"), "North")).Data!;
		var firstRoute = (await CreateRouteAsync(mediumId, UniqueName("First shared route"))).Data!;
		var secondRoute = (await CreateRouteAsync(mediumId, UniqueName("Second shared route"))).Data!;
		await AssignRouteStopsAsync(mediumId, firstRoute.Id, stop.Id);
		await AssignRouteStopsAsync(mediumId, secondRoute.Id, stop.Id);

		using var services = Factory.Services.CreateScope();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var models = services.ServiceProvider.GetRequiredService<IRepository<TransportPricingModel, Guid>>();
		var modelId = Guid.NewGuid();
		DateOnly start;
		using (var seed = units.Begin(requiresNew: true))
		{
			var year = await services.ServiceProvider.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(yearId);
			start = DateOnly.FromDateTime(year.StartDate);
			await models.InsertAsync(new TransportPricingModel(modelId, tenantId, yearId, TransportPricingModelType.StopBased,
				TransportFeeFrequency.Quarterly, start, null, null, null, DateTime.UtcNow));
			var prices = services.ServiceProvider.GetRequiredService<IRepository<TransportRouteStopPrice, Guid>>();
			await prices.InsertAsync(new TransportRouteStopPrice(Guid.NewGuid(), tenantId, yearId, firstRoute.Id, stop.Id, start, 300m));
			await prices.InsertAsync(new TransportRouteStopPrice(Guid.NewGuid(), tenantId, yearId, secondRoute.Id, stop.Id, start, 600m));
			await seed.CompleteAsync();
		}

		try
		{
			var contextUrl = $"{stopPath}/pricing-context{medium}&stopId={stop.Id}";
			var context = (await GetAndReadAsync<Result<TransportStopPricingContextDto>>(contextUrl)).Data!;
			context.AcademicYearId.ShouldBe(yearId);
			context.StopBased.ShouldBeTrue();
			context.CanEdit.ShouldBeTrue();
			context.FeePeriod.ShouldBe("Quarterly");
			context.StopFare.ShouldBeNull();
			context.EffectiveFrom.ShouldNotBeNull();
			var effective = context.EffectiveFrom!.Value;

			using var missing = await Client.PostAsJsonAsync(stopPath + medium,
				new { stopName = UniqueName("No shared fare"), landmark = "Gate" }, JsonOptions);
			missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await missing.Content.ReadAsStringAsync());
			(await missing.Content.ReadAsStringAsync()).ShouldContain(TransportFareRuleErrorCodes.StopFareRequired);

			using var operationsOnly = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
			operationsOnly.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
				ShikshaMitraSubModulePermissions.StopManagement);
			var stopUrl = $"{stopPath}/{stop.Id}{medium}";
			using var ordinaryEdit = await operationsOnly.PutAsJsonAsync(stopUrl,
				new { stopName = stop.StopName, landmark = "Gate", description = "Ask at reception" }, JsonOptions);
			ordinaryEdit.StatusCode.ShouldBe(HttpStatusCode.OK, await ordinaryEdit.Content.ReadAsStringAsync());
			using var forbidden = await operationsOnly.PutAsJsonAsync(stopUrl,
				new { stopName = stop.StopName, landmark = "Gate", stopFare = 475m }, JsonOptions);
			forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await forbidden.Content.ReadAsStringAsync());

			var free = (await PostAndReadAsync<Result<TransportStopDto>>(stopPath + medium,
				new { stopName = UniqueName("Free shared stop"), landmark = "Gate", stopFare = 0m })).Data!;
			free.StopFare.ShouldBe(0m);

			using var save = await Client.PutAsJsonAsync(stopUrl,
				new { stopName = stop.StopName, landmark = "Gate", stopFare = 475m, stopFareEffectiveFrom = effective }, JsonOptions);
			save.StatusCode.ShouldBe(HttpStatusCode.OK, await save.Content.ReadAsStringAsync());
			var saved = (await save.Content.ReadFromJsonAsync<Result<TransportStopDto>>(JsonOptions))!.Data!;
			saved.StopFare.ShouldBe(475m);
			saved.StopFareEffectiveFrom.ShouldBe(effective);

			foreach (var routeId in new[] { firstRoute.Id, secondRoute.Id })
			{
				var endpoint = $"/api/transport/routes/{routeId}/stops{medium}";
				var routeStops = (await GetAndReadAsync<Result<TransportRouteStopDto[]>>(endpoint)).Data!;
				routeStops.ShouldHaveSingleItem().SharedStopFare.ShouldBeTrue();
				routeStops[0].StopFare.ShouldBe(475m);
				using var overridden = await Client.PostAsJsonAsync(endpoint,
					new AssignTransportRouteStopsDto
					{
						Stops = [new() { StopId = stop.Id, Order = 1, Pricing = new(999m, effective.AddDays(1)) }]
					}, JsonOptions);
				overridden.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await overridden.Content.ReadAsStringAsync());
				(await overridden.Content.ReadAsStringAsync()).ShouldContain(TransportFareRuleErrorCodes.SharedStopFare);
			}

			using var read = units.Begin(requiresNew: true);
			var reader = services.ServiceProvider.GetRequiredService<TransportRouteStopPricingReader>();
			(await reader.ResolveAmountAsync(yearId, firstRoute.Id, stop.Id, start)).ShouldBe(300m);
			(await reader.ResolveAmountAsync(yearId, secondRoute.Id, stop.Id, start)).ShouldBe(600m);
			var amounts = await reader.GetPricesForRoutesAsync(yearId, [firstRoute.Id, secondRoute.Id], [stop.Id], effective);
			amounts[(firstRoute.Id, stop.Id)].Amount.ShouldBe(475m);
			amounts[(secondRoute.Id, stop.Id)].Id.ShouldBe(amounts[(firstRoute.Id, stop.Id)].Id);
			await read.CompleteAsync();
		}
		finally
		{
			using var cleanup = units.Begin(requiresNew: true);
			await models.DeleteAsync(modelId);
			await cleanup.CompleteAsync();
		}
	}

	private async Task<Guid> CreateSharedStopFareMediumAsync(Guid yearId)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(yearId);
		var board = await services.GetRequiredService<EducationBoardManager>()
			.CreateAsync(year.Id, EducationBoardType.CBSE, year.StartDate, year.EndDate);
		await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, autoSave: true);
		var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English");
		await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium);
		await unit.CompleteAsync();
		return medium.Id;
	}
}
