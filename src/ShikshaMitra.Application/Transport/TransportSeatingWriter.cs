using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportSeatingWriter(
	IRepository<TransportSeatAllocation, Guid> seats,
	IRepository<TransportMemberRouteAssignment, Guid> assignments,
	TransportSeatingReader reader,
	IGuidGenerator guids,
	ICurrentTenant tenant) : ITransientDependency
{
	internal sealed record Prepared(List<TransportSeatAllocation> Close, List<TransportSeatAllocation> Insert);

	internal async Task<Prepared> PrepareApprovalAsync(Guid yearId, Guid routeId, Guid assignmentId,
		Guid? priorAssignmentId, Guid? pickup, Guid? drop, bool student, DateTime date,
		IReadOnlyList<TransportSeatSelectionDto>? selections)
	{
		var context = await reader.LoadAsync(yearId, routeId, date, includeFuture: true);
		var eligible = context.Timings.Where(timing =>
		{
			var stop = timing.Trip.Direction == "Pickup" ? pickup : drop;
			return stop.HasValue && timing.StopIds.Contains(stop.Value);
		}).GroupBy(timing => timing.Trip.Direction).Where(group => group.Count() == 1).SelectMany(group => group).ToArray();
		foreach (var timing in eligible.Where(timing => timing.IsReady))
			ValidateCapacity(context, timing, priorAssignmentId, student);
		if (selections == null || selections.Count == 0) return new([], []);
		if (!student || selections.Count > 2 || selections.Any(selection => selection.SwapWithAllocationId.HasValue))
			throw Invalid();
		var existing = context.Occupied.Where(seat => seat.AssignmentId == priorAssignmentId).ToList();
		var close = new List<TransportSeatAllocation>();
		var insert = new List<TransportSeatAllocation>();
		foreach (var selection in selections)
		{
			var timing = RequireTiming(eligible, selection);
			if (insert.Any(seat => seat.Direction == timing.Trip.Direction)) throw Invalid();
			var current = existing.Where(seat => seat.Direction == timing.Trip.Direction).ToList();
			if (current.Any(seat => seat.EffectiveFrom > date)) throw Conflict();
			if (context.Occupied.Any(seat => seat.ScheduledTripId == timing.Trip.Id && seat.Row == selection.Row &&
				seat.Position == selection.Position && seat.AssignmentId != priorAssignmentId)) throw Conflict();
			close.AddRange(current);
			insert.Add(New(yearId, assignmentId, timing, selection.Row, selection.Position, date, null));
		}
		return new(close, insert);
	}

	internal async Task<Prepared> PrepareChangeAsync(Guid yearId, ChangeTransportSeatDto input, DateTime date)
	{
		if (input.Selections == null || input.Selections.Count is < 1 or > 2 || input.Operation is not ("Assign" or "Release" or "Swap") ||
			input.Operation == "Release" && input.Selections.Count != 1 ||
			input.Operation != "Swap" && input.Selections.Any(selection => selection.SwapWithAllocationId.HasValue)) throw Invalid();
		var assignment = await assignments.FindAsync(input.AssignmentId);
		if (assignment == null || assignment.AcademicYearId != yearId || assignment.TenantId != tenant.Id ||
			assignment.EffectiveFrom > date || assignment.EffectiveTo <= date) throw Invalid();
		var context = await reader.LoadAsync(yearId, assignment.RouteId, date, includeFuture: true);
		var rider = context.Riders.SingleOrDefault(row => row.Assignment.Id == assignment.Id);
		if (rider?.Member.StudentId == null || !context.VisibleAssignments.Contains(assignment.Id)) throw Invalid();
		var eligible = TransportSeatingReader.EligibleTimings(context, rider);
		var close = new List<TransportSeatAllocation>();
		var insert = new List<TransportSeatAllocation>();
		var directions = new HashSet<string>();
		Guid? swapStudent = null;
		Guid? swapVehicle = null;
		foreach (var selection in input.Selections)
		{
			var timing = eligible.SingleOrDefault(row => row.Trip.Id == selection.TripId) ?? throw Invalid();
			if (!directions.Add(timing.Trip.Direction)) throw Invalid();
			var own = context.Occupied.Where(seat => seat.AssignmentId == assignment.Id && seat.Direction == timing.Trip.Direction).ToList();
			if (own.Any(seat => seat.EffectiveFrom > date)) throw Conflict();
			var current = own.SingleOrDefault();
			if (current?.Id != selection.ExpectedAllocationId) throw Conflict();
			if (input.Operation == "Release")
			{
				if (current == null) throw Invalid();
				close.Add(current);
				continue;
			}
			RequireTiming(eligible, selection);
			if (current != null && current.ScheduledTripId == timing.Trip.Id && current.Row == selection.Row && current.Position == selection.Position)
			{
				if (input.Operation == "Swap") throw Invalid();
				continue;
			}
			var targets = context.Occupied.Where(seat => seat.ScheduledTripId == timing.Trip.Id && seat.Row == selection.Row &&
				seat.Position == selection.Position && seat.AssignmentId != assignment.Id).ToList();
			if (input.Operation == "Swap")
			{
				if (current == null || current.ScheduledTripId != timing.Trip.Id || current.LayoutId != selection.LayoutId ||
					current.VehicleId != timing.Vehicle!.Id || targets.Count != 1 || targets[0].EffectiveFrom > date ||
					targets[0].Id != selection.SwapWithAllocationId || !context.VisibleAssignments.Contains(targets[0].AssignmentId)) throw Conflict();
				var target = targets[0];
				var other = context.Riders.Single(row => row.Assignment.Id == target.AssignmentId);
				if (target.LayoutId != selection.LayoutId || target.VehicleId != timing.Vehicle.Id ||
					other.Member.StudentId == null || other.Assignment.EffectiveFrom > date || other.Assignment.EffectiveTo <= date ||
					!TransportSeatingReader.EligibleTimings(context, other).Any(candidate => candidate.Trip.Id == timing.Trip.Id) ||
					!TransportSeatAllocation.IsPassengerPosition(timing.Layout!.Definition, current.Row, current.Position))
					throw Conflict();
				// A combined swap is one atomic decision between the same two students
				// on the same vehicle. The two directions may have different seat numbers.
				if (swapStudent.HasValue && (swapStudent != target.AssignmentId || swapVehicle != timing.Vehicle.Id))
					throw Conflict();
				swapStudent = target.AssignmentId;
				swapVehicle = timing.Vehicle.Id;
				if (context.Occupied.Any(seat => seat.AssignmentId == other.Assignment.Id && seat.Direction == timing.Trip.Direction && seat.EffectiveFrom > date)) throw Conflict();
				close.Add(target);
				insert.Add(New(yearId, target.AssignmentId, timing, current.Row, current.Position, date, other.Assignment.EffectiveTo));
			}
			else if (targets.Count != 0) throw Conflict();
			if (current == null) ValidateAllocatedCount(context, timing, assignment.Id);
			if (current != null) close.Add(current);
			insert.Add(New(yearId, assignment.Id, timing, selection.Row, selection.Position, date, assignment.EffectiveTo));
		}
		return new(close, insert);
	}

	private static TransportSeatingReader.Timing RequireTiming(IEnumerable<TransportSeatingReader.Timing> timings, TransportSeatSelectionDto selection)
	{
		var timing = timings.SingleOrDefault(row => row.Trip.Id == selection.TripId);
		if (timing?.IsReady != true || timing.Layout!.Id != selection.LayoutId ||
			!TransportSeatAllocation.IsPassengerPosition(timing.Layout.Definition, selection.Row, selection.Position)) throw Invalid();
		return timing;
	}

	private static void ValidateAllocatedCount(TransportSeatingReader.Context context, TransportSeatingReader.Timing timing, Guid assignmentId)
	{
		if (context.Occupied.Where(seat => seat.ScheduledTripId == timing.Trip.Id && seat.AssignmentId != assignmentId)
			.Select(seat => seat.AssignmentId).Distinct().Count() >= TransportSeatingReader.StudentCapacity(context, timing)) throw Conflict();
	}

	private static void ValidateCapacity(TransportSeatingReader.Context context, TransportSeatingReader.Timing timing, Guid? prior, bool student)
	{
		var existing = context.Riders.Where(rider => rider.Assignment.Id != prior &&
			TransportSeatingReader.EligibleTimings(context, rider).Any(candidate => candidate.Trip.Id == timing.Trip.Id)).ToList();
		var studentCount = existing.Where(rider => rider.Member.StudentId.HasValue).Select(rider => rider.Member.StudentId).Distinct().Count();
		var staffCount = existing.Where(rider => rider.Member.EmployeeId.HasValue).Select(rider => rider.Member.EmployeeId).Distinct().Count();
		if (student) studentCount++; else staffCount++;
		var total = Math.Min(timing.Trip.SeatCapacity ?? 0, timing.Layout!.Definition.UsableCapacity);
		if (studentCount > timing.Capacity || studentCount + staffCount > total)
			throw new BusinessException(TransportErrorCodes.ApplicationCapacityExceeded);
	}

	private TransportSeatAllocation New(Guid yearId, Guid assignmentId, TransportSeatingReader.Timing timing,
		int row, int position, DateTime date, DateTime? end) => new(guids.Create(), tenant.Id, yearId, assignmentId,
			timing.Trip.Id, timing.Vehicle!.Id, timing.Layout!.Id, timing.Trip.Direction, row, position, date, end);

	internal async Task CommitAsync(Prepared prepared, DateTime date)
	{
		foreach (var row in prepared.Close.DistinctBy(seat => seat.Id))
		{
			row.Close(date);
			await seats.UpdateAsync(row, autoSave: true);
		}
		if (prepared.Insert.Count > 0) await seats.InsertManyAsync(prepared.Insert, autoSave: true);
	}

	internal async Task CloseAssignmentAsync(Guid assignmentId, DateTime date)
	{
		var rows = await seats.GetListAsync(seat => seat.AssignmentId == assignmentId && (seat.EffectiveTo == null || seat.EffectiveTo > date));
		foreach (var row in rows)
		{
			row.Close(date);
			await seats.UpdateAsync(row, autoSave: false);
		}
	}

	internal async Task EnsureTripCanChangeAsync(Guid tripId, DateTime date)
	{
		if (await seats.AnyAsync(seat => seat.ScheduledTripId == tripId && (seat.EffectiveTo == null || seat.EffectiveTo > date)))
			throw new BusinessException(TransportErrorCodes.SeatAllocationInUse);
	}

	internal async Task VerifyApprovalRetryAsync(Guid? assignmentId, IReadOnlyList<TransportSeatSelectionDto>? selections)
	{
		if (selections == null || selections.Count == 0) return;
		var rows = await seats.GetListAsync(seat => seat.AssignmentId == assignmentId && seat.EffectiveTo == null);
		if (selections.Any(selection => !rows.Any(seat => seat.ScheduledTripId == selection.TripId &&
			seat.LayoutId == selection.LayoutId && seat.Row == selection.Row && seat.Position == selection.Position))) throw Conflict();
	}

	private static BusinessException Invalid() => new(TransportErrorCodes.SeatAllocationInvalid);
	private static BusinessException Conflict() => new(TransportErrorCodes.SeatAllocationConflict);
}
