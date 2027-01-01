using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Seating_approval_and_later_assignment_prevent_conflicts_and_keep_history()
	{
		// The shared seeded academic year is fixed. Temporarily extend the isolated
		// test database's year so this test also exercises present-day seat changes.
		var pricing = (await GetAndReadAsync<Result<TransportPricingModelStateDto>>($"{PricingPath}?academicYearId={Factory.SeededAcademicYearId}")).Data!;
		var date = pricing.Today < pricing.AcademicYearStart ? pricing.AcademicYearStart : pricing.Today;
		var extended = date.AddDays(1) > pricing.AcademicYearEnd;
		DateTime originalEnd = default;
		if (extended)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var years = services.GetRequiredService<IRepository<AcademicYear, Guid>>();
			originalEnd = (await years.GetAsync(Factory.SeededAcademicYearId)).EndDate;
			await (await years.GetQueryableAsync()).Where(year => year.Id == Factory.SeededAcademicYearId)
				.ExecuteUpdateAsync(setters => setters.SetProperty(year => year.EndDate, date.AddDays(7).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)));
			await unit.CompleteAsync();
		}
		try { await ExerciseSeatingAsync(date); }
		finally
		{
			if (extended)
			{
				using var scope = Factory.Services.CreateScope();
				var services = scope.ServiceProvider;
				using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
				using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
				var years = services.GetRequiredService<IRepository<AcademicYear, Guid>>();
				await (await years.GetQueryableAsync()).Where(year => year.Id == Factory.SeededAcademicYearId)
					.ExecuteUpdateAsync(setters => setters.SetProperty(year => year.EndDate, originalEnd));
				await unit.CompleteAsync();
			}
		}
	}

	private async Task ExerciseSeatingAsync(DateOnly date)
	{
		var mediumId = Factory.SeededMediumId;
		var scope = $"?academicMediumId={mediumId}";
		var setup = await GetVehicleSetupAsync(mediumId);
		var layout = new TransportSeatLayoutDefinition(6, 2, 2, "RowLetter", "Right", "Left", 5, [new(6, 5, "Unavailable")]);
		var template = (await PostAndReadAsync<Result<TransportSeatLayoutDto>>($"/api/transport/seat-layouts{scope}", new SaveTransportSeatLayoutDto
			{ Name = UniqueName("Allocation layout"), VehicleTypeId = setup.VehicleTypeId, Definition = layout })).Data!;
		var registration = RegistrationInput(setup);
		registration.OwnershipType = "SchoolOwned";
		registration.SeatingCapacity = 25;
		registration.SeatLayout = new() { TemplateId = template.Id, TemplateConcurrencyStamp = template.ConcurrencyStamp, Definition = layout };
		var vehicle = (await PostAndReadAsync<Result<TransportVehicleDto>>(VehicleRegistrationPath(mediumId), registration)).Data!;
		var layoutId = vehicle.SeatLayout!.Id;
		var stop = (await CreateStopAsync(mediumId, UniqueName("Seat stop"), "Passenger")).Data!;
		var route = await CreatePlanningDraftForDeletionAsync(scope);
		var routeId = Guid.Parse(route.Split('/')[^1]);
		using var edit = await Client.PutAsJsonAsync($"{route}/draft-details{scope}", new { routeName = UniqueName("Seating route"), routeCode = $"TR{Guid.NewGuid():N}"[..10], serviceDirection = "Both" }, JsonOptions);
		edit.StatusCode.ShouldBe(HttpStatusCode.OK, await edit.Content.ReadAsStringAsync());
		await AssignRouteStopsAsync(mediumId, routeId, stop.Id);
		var pickup = await SaveTiming("Pickup", "07:00", "08:00");
		var drop = await SaveTiming("Drop", "14:00", "15:00");
		using var publish = await Client.PostAsync($"{route}/publish{scope}", null);
		publish.StatusCode.ShouldBe(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync());
		var selection = new TransportSeatSelectionDto(pickup.Id, layoutId, 3, 1);
		var first = await Approve([selection, new(drop.Id, layoutId, 3, 1)]);
		var second = await Approve(null);
		var grNumber = $"GR-{Guid.NewGuid():N}";
		// Existing transport members may have incomplete academic snapshots.
		using (var memberScope = Factory.Services.CreateScope())
		{
			var services = memberScope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var memberRepository = services.GetRequiredService<IRepository<TransportMember, Guid>>();
			var member = await memberRepository.GetAsync(row => row.StudentId == first.StudentId && row.AcademicYearId == Factory.SeededAcademicYearId);
			member.UpdateSnapshot(member.DisplayName, null, member.Role, null, null, member.PhoneNo, member.PhotoUrl);
			await memberRepository.UpdateAsync(member);
			var studentRepository = services.GetRequiredService<IStudentRepository>();
			var students = await studentRepository.GetQueryableWithoutAutoIncludesAsync();
			var student = await students.SingleAsync(row => row.Id == first.StudentId!.Value);
			student.AssignGrNumber(grNumber);
			await studentRepository.UpdateAsync(student);
			await unit.CompleteAsync();
		}
		var path = $"/api/transport/seating/workspace{scope}&routeId={routeId}&effectiveDate={date:yyyy-MM-dd}";
		var workspace = (await GetAndReadAsync<Result<TransportSeatingWorkspaceDto>>(path)).Data!;
		var firstStudent = workspace.Students.Single(student => student.StudentId == first.StudentId);
		first.ClassName.ShouldNotBeNullOrWhiteSpace();
		firstStudent.ClassName.ShouldBe(first.ClassName);
		firstStudent.DivisionName.ShouldBe(first.DivisionName);
		firstStudent.MemberCode.ShouldBe(grNumber);
		var firstAssignment = firstStudent.AssignmentId;
		var secondAssignment = workspace.Students.Single(student => student.StudentId == second.StudentId).AssignmentId;
		workspace.Timings.ShouldAllBe(timing => timing.StudentCapacity == 24 && timing.Occupied.Count == 1);
		workspace.Timings.Single(timing => timing.Direction == "Pickup").Occupied.Single().AssignmentId.ShouldBe(firstAssignment);
		var change = new ChangeTransportSeatDto { AssignmentId = secondAssignment, EffectiveDate = date, Selections = [selection] };
		var changePath = $"/api/transport/seating/assignment{scope}";
		using var conflict = await Client.PutAsJsonAsync(changePath, change, JsonOptions);
		conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict, await conflict.Content.ReadAsStringAsync());
		change.Selections = [new(pickup.Id, layoutId, 6, 5)];
		using var unavailable = await Client.PutAsJsonAsync(changePath, change, JsonOptions);
		unavailable.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		change.Selections = [new(pickup.Id, layoutId, 3, 2), new(drop.Id, layoutId, 3, 3)];
		using var assigned = await Client.PutAsJsonAsync(changePath, change, JsonOptions);
		assigned.StatusCode.ShouldBe(HttpStatusCode.NoContent, await assigned.Content.ReadAsStringAsync());
		workspace = (await GetAndReadAsync<Result<TransportSeatingWorkspaceDto>>(path)).Data!;
		var occupancy = workspace.Timings.Single(timing => timing.Direction == "Pickup").Occupied;
		var own = occupancy.Single(seat => seat.AssignmentId == secondAssignment);
		var other = occupancy.Single(seat => seat.AssignmentId == firstAssignment);
		change.Operation = "Swap";
		change.Selections = [new(pickup.Id, layoutId, 3, 1, own.AllocationId, other.AllocationId)];
		using var swapped = await Client.PutAsJsonAsync(changePath, change, JsonOptions);
		swapped.StatusCode.ShouldBe(HttpStatusCode.NoContent, await swapped.Content.ReadAsStringAsync());
		workspace = (await GetAndReadAsync<Result<TransportSeatingWorkspaceDto>>(path)).Data!;
		own = workspace.Timings.Single(timing => timing.Direction == "Pickup").Occupied.Single(seat => seat.AssignmentId == secondAssignment);
		own.Position.ShouldBe(1);
		var pickupOther = workspace.Timings.Single(timing => timing.Direction == "Pickup").Occupied.Single(seat => seat.AssignmentId == firstAssignment);
		var dropOwn = workspace.Timings.Single(timing => timing.Direction == "Drop").Occupied.Single(seat => seat.AssignmentId == secondAssignment);
		var dropOther = workspace.Timings.Single(timing => timing.Direction == "Drop").Occupied.Single(seat => seat.AssignmentId == firstAssignment);
		dropOwn.Position.ShouldBe(3);
		var pickupSwap = new TransportSeatSelectionDto(pickup.Id, layoutId, pickupOther.Row, pickupOther.Position, own.AllocationId, pickupOther.AllocationId);
		// A stale second-direction allocation must reject the entire swap.
		change.Selections = [pickupSwap, new(drop.Id, layoutId, dropOther.Row, dropOther.Position, dropOwn.AllocationId, pickupOther.AllocationId)];
		using var staleBoth = await Client.PutAsJsonAsync(changePath, change, JsonOptions);
		staleBoth.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		workspace = (await GetAndReadAsync<Result<TransportSeatingWorkspaceDto>>(path)).Data!;
		workspace.Timings.Single(timing => timing.Direction == "Pickup").Occupied.Single(seat => seat.AssignmentId == secondAssignment).AllocationId.ShouldBe(own.AllocationId);
		change.Selections = [pickupSwap, new(drop.Id, layoutId, dropOther.Row, dropOther.Position, dropOwn.AllocationId, dropOther.AllocationId)];
		using var bothSwapped = await Client.PutAsJsonAsync(changePath, change, JsonOptions);
		bothSwapped.StatusCode.ShouldBe(HttpStatusCode.NoContent, await bothSwapped.Content.ReadAsStringAsync());
		workspace = (await GetAndReadAsync<Result<TransportSeatingWorkspaceDto>>(path)).Data!;
		own = workspace.Timings.Single(timing => timing.Direction == "Pickup").Occupied.Single(seat => seat.AssignmentId == secondAssignment);
		own.Position.ShouldBe(2);
		workspace.Timings.Single(timing => timing.Direction == "Drop").Occupied.Single(seat => seat.AssignmentId == secondAssignment).Position.ShouldBe(1);
		workspace.Timings.Single(timing => timing.Direction == "Drop").Occupied.Single(seat => seat.AssignmentId == firstAssignment).Position.ShouldBe(3);
		change.Operation = "Release";
		change.Selections = [new(pickup.Id, layoutId, own.Row, own.Position, own.AllocationId)];
		using var released = await Client.PutAsJsonAsync(changePath, change, JsonOptions);
		released.StatusCode.ShouldBe(HttpStatusCode.NoContent, await released.Content.ReadAsStringAsync());
		var history = (await GetAndReadAsync<Result<TransportSeatHistoryDto[]>>($"/api/transport/seating/history/{secondAssignment}{scope}")).Data!;
		history.Length.ShouldBe(5);
		history.Count(row => row.EffectiveTo.HasValue).ShouldBe(4);
		history.Single(row => !row.EffectiveTo.HasValue).Direction.ShouldBe("Drop");

		// A future route transfer preserves the existing route and seats until its effective date.
		var targetStop = (await CreateStopAsync(mediumId, UniqueName("Transfer stop"), "Passenger")).Data!;
		var targetPath = await CreatePlanningDraftForDeletionAsync(scope);
		var targetRouteId = Guid.Parse(targetPath.Split('/')[^1]);
		using var targetEdit = await Client.PutAsJsonAsync($"{targetPath}/draft-details{scope}",
			new { routeName = UniqueName("Transfer route"), routeCode = $"TR{Guid.NewGuid():N}"[..10], serviceDirection = "Both" }, JsonOptions);
		targetEdit.StatusCode.ShouldBe(HttpStatusCode.OK, await targetEdit.Content.ReadAsStringAsync());
		await AssignRouteStopsAsync(mediumId, targetRouteId, targetStop.Id);
		var targetPickup = await SaveDestinationTiming("Pickup", "09:00", "10:00");
		var targetDrop = await SaveDestinationTiming("Drop", "16:00", "17:00");
		using var targetPublish = await Client.PostAsync($"{targetPath}/publish{scope}", null);
		targetPublish.StatusCode.ShouldBe(HttpStatusCode.OK, await targetPublish.Content.ReadAsStringAsync());
		var transferContext = (await GetAndReadAsync<Result<TransportRouteTransferContextDto>>(
			$"/api/transport/members/{first.MemberId}/transfer-context{scope}")).Data!;
		transferContext.SourceAssignmentId.ShouldBe(firstAssignment);
		transferContext.Service.ShouldBe("Both");
		transferContext.CurrentSeats.Count.ShouldBe(2);
		transferContext.Routes.Single(row => row.RouteId == targetRouteId).PickupStops.Single().StopId.ShouldBe(targetStop.Id);
		var transferDate = date.AddDays(1);
		var transferInput = new CreateUpdateTransportApplicationDto
		{
			ApplicationType = TransportApplicationType.RouteTransfer, MemberType = TransportMemberType.Student,
			MemberId = first.MemberId, StudentId = first.StudentId, TransferSourceAssignmentId = firstAssignment,
			PreferredRouteId = targetRouteId, RequestedPickupStopId = targetStop.Id, RequestedDropStopId = targetStop.Id,
			PickupType = "both", RequestedStartDate = transferDate, Description = "Family moved"
		};
		var transfer = await CreateTransportApplicationAsync(mediumId, transferInput);
		transfer.Status.ShouldBe(TransportApplicationStatus.Pending);
		transfer.TransferSourceAssignmentId.ShouldBe(firstAssignment);
		var approveInput = new ChangeTransportApplicationStatusDto
		{
			Status = TransportApplicationStatus.Approved, RouteId = targetRouteId, PickupStopId = targetStop.Id,
			DropStopId = targetStop.Id, EffectiveDate = transferDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
			SeatSelections = [new(targetPickup.Id, layoutId, 2, 1), new(targetDrop.Id, layoutId, 2, 1)]
		};
		var approvalPath = $"/api/transport/applications/{transfer.Id}/status{scope}";
		using var unconfirmed = await Client.PutAsJsonAsync(approvalPath, approveInput, JsonOptions);
		unconfirmed.IsSuccessStatusCode.ShouldBeFalse(await unconfirmed.Content.ReadAsStringAsync());
		var futureSourcePath = $"/api/transport/seating/workspace{scope}&routeId={routeId}&effectiveDate={transferDate:yyyy-MM-dd}";
		var futureTargetPath = $"/api/transport/seating/workspace{scope}&routeId={targetRouteId}&effectiveDate={transferDate:yyyy-MM-dd}";
		var pendingSource = (await GetAndReadAsync<Result<TransportSeatingWorkspaceDto>>(futureSourcePath)).Data!;
		pendingSource.Students.ShouldContain(row => row.AssignmentId == firstAssignment);
		var pendingTarget = (await GetAndReadAsync<Result<TransportSeatingWorkspaceDto>>(futureTargetPath)).Data!;
		pendingTarget.Students.ShouldNotContain(row => row.StudentId == first.StudentId);
		var options = (await GetAndReadAsync<Result<TransportSuggestedRouteDto[]>>(
			$"/api/transport/applications/route-options{scope}&pickupType=both&pickupStopId={targetStop.Id}&dropStopId={targetStop.Id}&effectiveDate={transferDate:yyyy-MM-dd}")).Data!;
		var targetQuote = options.Single(row => row.RouteId == targetRouteId);
		transferInput.ParentConfirmationMethod = "Phone";
		transferInput.TransferConfirmedFareAmount = targetQuote.EstimatedFeeAmount;
		transferInput.TransferConfirmedFeePeriod = targetQuote.FeePeriod;
		using var confirmed = await Client.PutAsJsonAsync($"/api/transport/applications/{transfer.Id}{scope}", transferInput, JsonOptions);
		confirmed.StatusCode.ShouldBe(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
		using var approvedTransfer = await Client.PutAsJsonAsync(approvalPath, approveInput, JsonOptions);
		approvedTransfer.StatusCode.ShouldBe(HttpStatusCode.OK, await approvedTransfer.Content.ReadAsStringAsync());
		var beforeTransfer = (await GetAndReadAsync<Result<TransportSeatingWorkspaceDto>>(path)).Data!;
		beforeTransfer.Students.ShouldContain(row => row.AssignmentId == firstAssignment);
		var afterSource = (await GetAndReadAsync<Result<TransportSeatingWorkspaceDto>>(futureSourcePath)).Data!;
		afterSource.Students.ShouldNotContain(row => row.AssignmentId == firstAssignment);
		var afterTarget = (await GetAndReadAsync<Result<TransportSeatingWorkspaceDto>>(futureTargetPath)).Data!;
		var newAssignment = afterTarget.Students.Single(row => row.StudentId == first.StudentId).AssignmentId;
		newAssignment.ShouldNotBe(firstAssignment);
		afterTarget.Timings.ShouldAllBe(timing => timing.Occupied.Any(seat => seat.AssignmentId == newAssignment && seat.Row == 2 && seat.Position == 1));
		var oldHistory = (await GetAndReadAsync<Result<TransportSeatHistoryDto[]>>($"/api/transport/seating/history/{firstAssignment}{scope}")).Data!;
		oldHistory.ShouldAllBe(row => row.EffectiveTo.HasValue);
		var transferHistory = (await GetAndReadAsync<Result<TransportSeatHistoryDto[]>>($"/api/transport/seating/history/{newAssignment}{scope}")).Data!;
		transferHistory.Count(row => row.EffectiveTo == null).ShouldBe(2);
		transferHistory.Length.ShouldBe(oldHistory.Length + 2);

		async Task<TransportScheduledTripDto> SaveDestinationTiming(string direction, string start, string end) =>
			(await PostAndReadAsync<Result<TransportScheduledTripDto>>($"{targetPath}/scheduled-trips{scope}", new SaveTransportScheduledTripDto
			{ Name = direction, Direction = direction, StartTime = start, EndTime = end, OperatingDays = [1, 2, 3, 4, 5, 6], SeatCapacity = 25,
				VehicleId = vehicle.Id, Stops = [new TransportScheduledTripStopDto(targetStop.Id, 1, null, null)] })).Data!;

		async Task<TransportScheduledTripDto> SaveTiming(string direction, string start, string end) =>
			(await PostAndReadAsync<Result<TransportScheduledTripDto>>($"{route}/scheduled-trips{scope}", new SaveTransportScheduledTripDto
			{ Name = direction, Direction = direction, StartTime = start, EndTime = end, OperatingDays = [1, 2, 3, 4, 5, 6], SeatCapacity = 25,
				VehicleId = vehicle.Id, Stops = [new TransportScheduledTripStopDto(stop.Id, 1, null, null)] })).Data!;

		async Task<TransportApplicationDto> Approve(System.Collections.Generic.List<TransportSeatSelectionDto>? selections)
		{
			var student = await CreateTransportPassengerAsync();
			var request = await CreateTransportApplicationAsync(mediumId, new CreateUpdateTransportApplicationDto
			{ MemberType = TransportMemberType.Student, StudentId = student.Id, RequestedPickupStopId = stop.Id, RequestedDropStopId = stop.Id,
				PickupType = "both", RequestedStartDate = date });
			using var response = await Client.PutAsJsonAsync($"/api/transport/applications/{request.Id}/status{scope}", new ChangeTransportApplicationStatusDto
			{ Status = TransportApplicationStatus.Approved, RouteId = routeId, PickupStopId = stop.Id, DropStopId = stop.Id,
				EffectiveDate = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), SeatSelections = selections }, JsonOptions);
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<Result<TransportApplicationDto>>(JsonOptions))!.Data!;
		}
	}
}
