using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Theory]
	[InlineData(TransportPricingModelType.StopBased, 250)]
	[InlineData(TransportPricingModelType.DistanceBased, 250)]
	[InlineData(TransportPricingModelType.SchoolFixed, 800)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Split_request_can_hold_and_approve_once_on_a_route_with_directional_stop_coverage(
		TransportPricingModelType modelKind, int expectedAmount)
	{
		var mediumId = Factory.SeededMediumId;
		var scope = $"?academicMediumId={mediumId}";
		var student = await CreateTransportPassengerAsync();
		var pickup = (await CreateStopAsync(mediumId, UniqueName("Request pickup"), "Passenger")).Data!;
		var drop = (await CreateStopAsync(mediumId, UniqueName("Request drop"), "Passenger")).Data!;
		var pickupOnly = (await CreateStopAsync(mediumId, UniqueName("Pickup only"), "Passenger")).Data!;
		var route = await CreatePlanningDraftForDeletionAsync(scope);
		var routeId = Guid.Parse(route.Split('/')[^1]);
		using var edit = await Client.PutAsJsonAsync($"{route}/draft-details{scope}", new
		{
			routeName = UniqueName("Request split route"),
			routeCode = $"TR{Guid.NewGuid():N}"[..10],
			serviceDirection = "Both"
		}, JsonOptions);
		edit.StatusCode.ShouldBe(HttpStatusCode.OK, await edit.Content.ReadAsStringAsync());
		await AssignRouteStopsAsync(mediumId, routeId, pickup.Id, drop.Id, pickupOnly.Id);

		foreach (var (direction, stopId, start, end) in new[]
		{
			("Pickup", pickup.Id, "07:00", "08:00"),
			("Drop", drop.Id, "14:00", "15:00")
		})
		{
			using var save = await Client.PostAsJsonAsync($"{route}/scheduled-trips{scope}", new SaveTransportScheduledTripDto
			{
				Name = direction,
				Direction = direction,
				StartTime = start,
				EndTime = end,
				OperatingDays = [1, 2, 3, 4, 5, 6],
				SeatCapacity = 10,
				Stops = direction == "Drop"
					? [new TransportScheduledTripStopDto(stopId, 1, null, null), new TransportScheduledTripStopDto(pickup.Id, 2, null, null)]
					: [new TransportScheduledTripStopDto(stopId, 1, null, null), new TransportScheduledTripStopDto(pickupOnly.Id, 2, null, null)]
			}, JsonOptions);
			save.StatusCode.ShouldBe(HttpStatusCode.OK, await save.Content.ReadAsStringAsync());
		}

		var optionsPath = $"/api/transport/applications/route-options{scope}&pickupType=both";
		var matching = $"{optionsPath}&pickupStopId={pickup.Id}&dropStopId={drop.Id}";
		(await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(matching)).Data!.ShouldBeEmpty();
		(await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(matching + "&includeLinkedRoutes=true"))
			.Data!.ShouldBeEmpty();
		using var publish = await Client.PostAsync($"{route}/publish{scope}", null);
		publish.StatusCode.ShouldBe(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync());
		var options = (await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(matching)).Data!;
		options.Single().RouteId.ShouldBe(routeId);
		options.Single().Capacity.ShouldBe(10);
		options.Single().CanAssign.ShouldBe(true);
		options.Single().ServiceCoverage.ShouldBe("Both");
		var swapped = $"{optionsPath}&pickupStopId={drop.Id}&dropStopId={pickup.Id}";
		(await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(swapped)).Data!.ShouldBeEmpty();
		var partial = (await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(
			swapped + "&includeLinkedRoutes=true")).Data!.Single();
		partial.RouteId.ShouldBe(routeId);
		partial.CanAssign.ShouldBe(false);
		partial.ServiceCoverage.ShouldBe("Drop");
		partial.EstimatedFeeAmount.ShouldBeNull();
		var pickupBoth = $"{optionsPath}&pickupStopId={pickupOnly.Id}&dropStopId={pickupOnly.Id}";
		(await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(pickupBoth)).Data!.ShouldBeEmpty();
		partial = (await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(
			pickupBoth + "&includeLinkedRoutes=true")).Data!.Single();
		partial.CanAssign.ShouldBe(false);
		partial.ServiceCoverage.ShouldBe("Pickup");
		var pickupMatch = $"/api/transport/applications/route-options{scope}&pickupType=pickup&pickupStopId={pickupOnly.Id}";
		var eligiblePickup = (await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(pickupMatch)).Data!.Single();
		eligiblePickup.CanAssign.ShouldBe(true);
		eligiblePickup.ServiceCoverage.ShouldBe("Pickup");

		var pricing = (await GetAndReadAsync<Result<TransportPricingModelStateDto>>(
			$"{PricingPath}?academicYearId={Factory.SeededAcademicYearId}")).Data!;
		var nextSchoolDay = pricing.Today.AddDays(1);
		var date = nextSchoolDay < pricing.AcademicYearStart ? pricing.AcademicYearStart : nextSchoolDay;
		if (date > pricing.AcademicYearEnd)
			date = pricing.AcademicYearEnd;

		var yearId = Factory.SeededAcademicYearId;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var models = services.ServiceProvider.GetRequiredService<IRepository<TransportPricingModel, Guid>>();
		var model = new TransportPricingModel(Guid.NewGuid(), tenantId, yearId, modelKind, TransportFeeFrequency.Monthly,
			pricing.AcademicYearStart, modelKind == TransportPricingModelType.SchoolFixed ? 800m : null,
			modelKind == TransportPricingModelType.DistanceBased ? 40m : null, null, DateTime.UtcNow);
		using (var seed = units.Begin(requiresNew: true))
		{
			await models.InsertAsync(model);
			if (modelKind == TransportPricingModelType.StopBased)
			{
				var prices = services.ServiceProvider.GetRequiredService<IRepository<TransportRouteStopPrice, Guid>>();
				await prices.InsertAsync(new TransportRouteStopPrice(Guid.NewGuid(), tenantId, yearId, routeId, pickup.Id, date, 200m));
				await prices.InsertAsync(new TransportRouteStopPrice(Guid.NewGuid(), tenantId, yearId, routeId, drop.Id, date, 300m));
			}
			if (modelKind == TransportPricingModelType.DistanceBased)
			{
				var distances = services.ServiceProvider.GetRequiredService<IRepository<TransportFareStopDistance, Guid>>();
				await distances.InsertAsync(new TransportFareStopDistance(Guid.NewGuid(), tenantId, yearId, mediumId, routeId,
					pickup.Id, TransportFareService.Pickup, 5m, TransportFareDistanceSource.Manual));
				await distances.InsertAsync(new TransportFareStopDistance(Guid.NewGuid(), tenantId, yearId, mediumId, routeId,
					drop.Id, TransportFareService.Pickup, 7.5m, TransportFareDistanceSource.Manual));
			}
			await seed.CompleteAsync();
		}

		try
		{
			var priced = (await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(
				$"{matching}&effectiveDate={date:yyyy-MM-dd}")).Data!.Single();
			priced.EstimatedFeeAmount.ShouldBe((decimal)expectedAmount);
			priced.FeePeriod.ShouldBe("Monthly");
			var sameStop = (await GetAndReadAsync<Result<List<TransportSuggestedRouteDto>>>(
				$"{optionsPath}&pickupStopId={pickup.Id}&dropStopId={pickup.Id}&effectiveDate={date:yyyy-MM-dd}")).Data!.Single();
			sameStop.EstimatedFeeAmount.ShouldBe(modelKind == TransportPricingModelType.SchoolFixed ? 800m : 200m);
			await HoldAndApproveAsync();
		}
		finally
		{
			using var clean = units.Begin(requiresNew: true);
			await models.HardDeleteAsync(await models.GetAsync(model.Id));
			await clean.CompleteAsync();
		}

		async Task HoldAndApproveAsync()
		{
			var input = new CreateUpdateTransportApplicationDto
			{
				MemberType = TransportMemberType.Student,
				StudentId = student.Id,
				RequestedPickupStopId = pickup.Id,
				PickupType = "both",
				RequestedStartDate = date,
				RequestedGooglePlaceId = "synthetic-request-place",
				RequestedLatitude = 21.17m,
				RequestedLongitude = 72.83m
			};
			var application = await CreateTransportApplicationAsync(mediumId, input);
			application.RequestedGooglePlaceId.ShouldBe("synthetic-request-place");
			application.RequestedLatitude.ShouldBeNull();
			application.RequestedLongitude.ShouldBeNull();
			var requestPath = $"/api/transport/applications/{application.Id}";
			input.InitialStatus = TransportApplicationStatus.Hold;
			using var invalidHold = await Client.PutAsJsonAsync(requestPath + scope, input, JsonOptions);
			invalidHold.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			input.Remarks = "Waiting for a drop stop";
			using var hold = await Client.PutAsJsonAsync(requestPath + scope, input, JsonOptions);
			hold.StatusCode.ShouldBe(HttpStatusCode.OK, await hold.Content.ReadAsStringAsync());
			(await hold.Content.ReadFromJsonAsync<Result<TransportApplicationDto>>(JsonOptions))!.Data!.Status
				.ShouldBe(TransportApplicationStatus.Hold);

			var approval = new ChangeTransportApplicationStatusDto
			{
				Status = TransportApplicationStatus.Approved,
				RouteId = routeId,
				PickupStopId = drop.Id,
				DropStopId = pickup.Id,
				EffectiveDate = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
			};
			using var wrongStops = await Client.PutAsJsonAsync(requestPath + "/status" + scope, approval, JsonOptions);
			wrongStops.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			approval.PickupStopId = pickup.Id;
			approval.DropStopId = drop.Id;
			using var approve = await Client.PutAsJsonAsync(requestPath + "/status" + scope, approval, JsonOptions);
			approve.StatusCode.ShouldBe(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());
			var result = (await approve.Content.ReadFromJsonAsync<Result<TransportApplicationDto>>(JsonOptions))!.Data!;
			result.Status.ShouldBe(TransportApplicationStatus.Approved);
			result.AssignedPickupStopId.ShouldBe(pickup.Id);
			result.AssignedDropStopId.ShouldBe(drop.Id);
			result.EffectiveStartDate.ShouldBe(date);
			result.EstimatedFeeAmount.ShouldBe((decimal)expectedAmount);
			result.FinanceSyncStatus.ShouldBe("Pending");
			using var retry = await Client.PutAsJsonAsync(requestPath + "/status" + scope, approval, JsonOptions);
			retry.StatusCode.ShouldBe(HttpStatusCode.OK, await retry.Content.ReadAsStringAsync());
			var assignments = (await GetAndReadAsync<Result<PagedResultDto<TransportMemberRouteAssignmentDto>>>(
				$"/api/transport/members/{result.MemberId}/assignments{scope}")).Data!;
			assignments.Items.Single().DropStopId.ShouldBe(drop.Id);
			assignments.Items.Single().FeeAmountSnapshot.ShouldBe((decimal)expectedAmount);
			if (date > pricing.Today)
			{
				assignments.Items.Single().IsCurrent.ShouldBeFalse();
				var member = (await GetAndReadAsync<Result<TransportMemberDto>>(
					$"/api/transport/members/{result.MemberId}{scope}")).Data!;
				member.CurrentRouteId.ShouldBeNull();
			}

			var plan = (await GetAndReadAsync<Result<TransportRoutePlanningDto>>($"{route}/planning{scope}")).Data!;
			var scheduledDrop = plan.ScheduledTrips.Single(trip => trip.Direction == "Drop");
			using var removeDrop = await Client.PutAsJsonAsync($"{route}/scheduled-trips/{scheduledDrop.Id}{scope}",
				new SaveTransportScheduledTripDto
				{
					Name = "Drop",
					Direction = "Drop",
					StartTime = "14:00",
					EndTime = "15:00",
					OperatingDays = [1, 2, 3, 4, 5, 6],
					SeatCapacity = 10,
					Stops = [new TransportScheduledTripStopDto(pickup.Id, 1, null, null)]
				}, JsonOptions);
			removeDrop.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			using var unlinkDrop = await Client.PostAsJsonAsync($"{route}/stops{scope}",
				new { stops = new[] { new { stopId = pickup.Id, order = 1 } } }, JsonOptions);
			unlinkDrop.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		}
	}
}
