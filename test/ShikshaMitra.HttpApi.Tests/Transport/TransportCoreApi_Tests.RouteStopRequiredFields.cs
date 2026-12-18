using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Finance.Charges;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Route_Stop_Required_Fields_Should_Keep_Blank_And_Zero_Amounts_Distinct()
	{
		var scope = $"?academicMediumId={Factory.SeededMediumId}";
		var path = "/api/transport/stops";
		var blankName = UniqueName("Pending Fare");
		using var blank = await Client.PostAsJsonAsync(path + scope, new { stopName = blankName, landmark = "Gate" }, JsonOptions);
		blank.StatusCode.ShouldBe(HttpStatusCode.OK, await blank.Content.ReadAsStringAsync());
		var blankStop = (await blank.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data;
		blankStop.GetProperty("amount").ValueKind.ShouldBe(JsonValueKind.Null);

		var freeName = UniqueName("Free Stop");
		using var free = await Client.PostAsJsonAsync(path + scope, new { stopName = freeName, landmark = "Gate", amount = 0m }, JsonOptions);
		free.StatusCode.ShouldBe(HttpStatusCode.OK, await free.Content.ReadAsStringAsync());
		var freeStop = (await free.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data;
		freeStop.GetProperty("amount").GetDecimal().ShouldBe(0m);

		var older = (await CreateStopAsync(Factory.SeededMediumId, UniqueName("Existing Fare"), "North")).Data!;
		var stopUrl = $"{path}/{older.Id}{scope}";
		using var omitted = await Client.PutAsJsonAsync(stopUrl, new { stopName = older.StopName, landmark = "New landmark" }, JsonOptions);
		omitted.StatusCode.ShouldBe(HttpStatusCode.OK, await omitted.Content.ReadAsStringAsync());
		var preserved = (await omitted.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data;
		preserved.GetProperty("amount").GetDecimal().ShouldBe(250m);
		preserved.GetProperty("approxKmFromSchool").GetDecimal().ShouldBe(3.5m);

		using var cleared = await Client.PutAsJsonAsync(stopUrl, new { stopName = older.StopName, landmark = "New landmark", amount = (decimal?)null }, JsonOptions);
		cleared.StatusCode.ShouldBe(HttpStatusCode.OK, await cleared.Content.ReadAsStringAsync());
		(await cleared.Content.ReadFromJsonAsync<Result<JsonElement>>(JsonOptions))!.Data.GetProperty("amount").ValueKind.ShouldBe(JsonValueKind.Null);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Route_Stop_Required_Fields_Should_Validate_Endpoints_While_Keeping_Old_Updates_Working()
	{
		var mediumId = Factory.SeededMediumId;
		var scopeQuery = $"?academicMediumId={mediumId}";
		const string routePath = "/api/transport/routes";
		var name = UniqueName("Route endpoints");
		var code = $"TR{Guid.NewGuid():N}"[..10];
		using var invalidCreate = await Client.PostAsJsonAsync($"{routePath}/drafts{scopeQuery}",
			new { routeName = name, routeCode = code, startPoint = "School" }, JsonOptions);
		invalidCreate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		using var created = await Client.PostAsJsonAsync($"{routePath}/drafts{scopeQuery}",
			new { routeName = name, routeCode = code, startPoint = " School ", endPoint = " Park " }, JsonOptions);
		created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
		var route = (await created.Content.ReadFromJsonAsync<Result<TransportRouteDto>>(JsonOptions))!.Data!;
		route.StartPoint.ShouldBe("School");
		route.EndPoint.ShouldBe("Park");

		var editUrl = $"{routePath}/{route.Id}/draft-details{scopeQuery}";
		using var omitted = await Client.PutAsJsonAsync(editUrl, new { routeName = name, routeCode = code, endPoint = "Library" }, JsonOptions);
		omitted.StatusCode.ShouldBe(HttpStatusCode.OK, await omitted.Content.ReadAsStringAsync());
		var updated = (await omitted.Content.ReadFromJsonAsync<Result<TransportRouteDto>>(JsonOptions))!.Data!;
		updated.StartPoint.ShouldBe("School");
		updated.EndPoint.ShouldBe("Library");

		using var blank = await Client.PutAsJsonAsync(editUrl,
			new { routeName = name, routeCode = code, startPoint = " ", endPoint = "Library" }, JsonOptions);
		blank.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		var legacyId = Guid.NewGuid();
		using (var services = Factory.Services.CreateScope())
		{
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var legacy = new TransportRoute(legacyId, tenantId, mediumId, name, $"TR{legacyId:N}"[..10], "",
				0, null, null, "", "", null, null, null, null);
			legacy.SetAcademicYear(Factory.SeededAcademicYearId);
			legacy.SetProperty("CreatedInTransportPlanner", true);
			await services.ServiceProvider.GetRequiredService<IRepository<TransportRoute, Guid>>().InsertAsync(legacy);
			await unit.CompleteAsync();
		}

		using var invalidPublish = await Client.PostAsync($"{routePath}/{legacyId}/publish{scopeQuery}", null);
		invalidPublish.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await invalidPublish.Content.ReadAsStringAsync()).ShouldContain("end point", Case.Insensitive);
	}

	[Theory]
	[InlineData(TransportPricingModelType.StopBased, 250, 500, 0)]
	[InlineData(TransportPricingModelType.SchoolFixed, 250, 500, 250)]
	[InlineData(TransportPricingModelType.DistanceBased, 200, 300, 0)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Application_Approval_Should_Snapshot_The_Effective_Pricing_Model(
		TransportPricingModelType kind, int originalAmount, int revisedAmount, int zeroStopAmount)
	{
		var mediumId = Factory.SeededMediumId;
		var yearId = Factory.SeededAcademicYearId;
		var scopeQuery = $"?academicMediumId={mediumId}";
		var route = (await CreateRouteAsync(mediumId, UniqueName("Rates Route"))).Data!;
		var priced = (await CreateStopAsync(mediumId, UniqueName("Priced Stop"), "North")).Data!;
		var zero = (await CreateStopAsync(mediumId, UniqueName("Free Stop"), "North")).Data!;
		var pending = (await CreateStopAsync(mediumId, UniqueName("Pending Stop"), "North")).Data!;
		await AssignRouteStopsAsync(mediumId, route.Id, priced.Id, zero.Id, pending.Id);

		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var models = services.GetRequiredService<IRepository<TransportPricingModel, Guid>>();
		var modelId = Guid.NewGuid();
		DateOnly firstDay;
		using (var seed = units.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(yearId);
			firstDay = DateOnly.FromDateTime(year.StartDate);
			var model = new TransportPricingModel(modelId, tenantId, yearId, kind,
				TransportFeeFrequency.Monthly, firstDay, kind == TransportPricingModelType.SchoolFixed ? 250m : null,
				kind == TransportPricingModelType.DistanceBased ? 40m : null, null, DateTime.UtcNow);
			if (kind != TransportPricingModelType.StopBased)
				model.ScheduleRate(firstDay.AddDays(1), firstDay, kind == TransportPricingModelType.SchoolFixed ? 500m : null,
					kind == TransportPricingModelType.DistanceBased ? 60m : null, null, DateTime.UtcNow);
			await models.InsertAsync(model);
			if (kind == TransportPricingModelType.StopBased)
			{
				var prices = services.GetRequiredService<IRepository<TransportRouteStopPrice, Guid>>();
				await prices.InsertAsync(new TransportRouteStopPrice(Guid.NewGuid(), tenantId, yearId, route.Id, priced.Id, firstDay, 250m));
				await prices.InsertAsync(new TransportRouteStopPrice(Guid.NewGuid(), tenantId, yearId, route.Id, priced.Id, firstDay.AddDays(1), 500m));
				await prices.InsertAsync(new TransportRouteStopPrice(Guid.NewGuid(), tenantId, yearId, route.Id, zero.Id, firstDay, 0m));
			}
			if (kind == TransportPricingModelType.DistanceBased)
			{
				var distances = services.GetRequiredService<IRepository<TransportFareStopDistance, Guid>>();
				await distances.InsertAsync(new TransportFareStopDistance(Guid.NewGuid(), tenantId, yearId, mediumId,
					route.Id, priced.Id, TransportFareService.Pickup, 5m, TransportFareDistanceSource.Manual));
				await distances.InsertAsync(new TransportFareStopDistance(Guid.NewGuid(), tenantId, yearId, mediumId,
					route.Id, priced.Id, TransportFareService.Drop, 10m, TransportFareDistanceSource.Manual));
				await distances.InsertAsync(new TransportFareStopDistance(Guid.NewGuid(), tenantId, yearId, mediumId,
					route.Id, zero.Id, TransportFareService.Pickup, 0m, TransportFareDistanceSource.Manual));
			}
			await seed.CompleteAsync();
		}

		try
		{
			var start = firstDay.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			var original = await ApproveAtAsync(priced.Id, start);
			var revised = await ApproveAtAsync(priced.Id, start.AddDays(1));
			var free = await ApproveAtAsync(zero.Id, start);
			var missing = await ApproveAtAsync(pending.Id, start);

			(await ReadSnapshotAsync(original.Id)).ShouldBe((decimal)originalAmount);
			(await ReadSnapshotAsync(revised.Id)).ShouldBe((decimal)revisedAmount);
			(await ReadSnapshotAsync(free.Id)).ShouldBe((decimal)zeroStopAmount);
			var missingAmount = await ReadSnapshotAsync(missing.Id);
			missingAmount.ShouldBe(kind == TransportPricingModelType.SchoolFixed ? 250m : (decimal?)null);
		}
		finally
		{
			using var cleanup = units.Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
			await models.HardDeleteAsync(await models.GetAsync(modelId));
			await cleanup.CompleteAsync();
		}

		async Task<TransportMemberDto> ApproveAtAsync(Guid stopId, DateTime effectiveDate)
		{
			var student = (await ChargeTestHelper.CreateStudentAsync(Client, Factory)).StudentId;
			return await CreateApprovedTransportMemberAsync(
				mediumId, TransportMemberType.Student, student, route.Id, stopId, effectiveDate);
		}

		async Task<decimal?> ReadSnapshotAsync(Guid memberId)
		{
			var assignments = await GetAndReadAsync<Result<PagedResultDto<TransportMemberRouteAssignmentDto>>>(
				$"/api/transport/members/{memberId}/assignments{scopeQuery}");
			return assignments.Data!.Items.Single().FeeAmountSnapshot;
		}
	}
}
