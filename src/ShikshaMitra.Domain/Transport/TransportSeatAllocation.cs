using System;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportSeatAllocation : AuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid AssignmentId { get; private set; }
	public Guid ScheduledTripId { get; private set; }
	public Guid VehicleId { get; private set; }
	public Guid LayoutId { get; private set; }
	public string Direction { get; private set; } = string.Empty;
	public int Row { get; private set; }
	public int Position { get; private set; }
	public DateTime EffectiveFrom { get; private set; }
	public DateTime? EffectiveTo { get; private set; }

	private TransportSeatAllocation() { }

	public TransportSeatAllocation(Guid id, Guid? tenantId, Guid academicYearId, Guid assignmentId,
		Guid scheduledTripId, Guid vehicleId, Guid layoutId, string direction, int row, int position,
		DateTime effectiveFrom, DateTime? effectiveTo) : base(id)
	{
		if (direction is not ("Pickup" or "Drop") || row < 1 || position < 1 || effectiveTo < effectiveFrom)
			throw new BusinessException(TransportErrorCodes.SeatAllocationInvalid);
		TenantId = tenantId;
		AcademicYearId = academicYearId;
		AssignmentId = assignmentId;
		ScheduledTripId = scheduledTripId;
		VehicleId = vehicleId;
		LayoutId = layoutId;
		Direction = direction;
		Row = row;
		Position = position;
		EffectiveFrom = effectiveFrom;
		EffectiveTo = effectiveTo;
	}

	public static bool IsPassengerPosition(TransportSeatLayoutDefinition layout, int row, int position) =>
		row >= 1 && row <= layout.Rows && position >= 1 &&
		position <= (row == layout.Rows && layout.LastRowSeats.HasValue ? layout.LastRowSeats.Value : layout.LeftSeats + layout.RightSeats) &&
		!layout.Overrides.Any(cell => cell.Row == row && cell.Position == position);

	public void Close(DateTime date)
	{
		var end = date < EffectiveFrom ? EffectiveFrom : date;
		if (!EffectiveTo.HasValue || end < EffectiveTo.Value)
			EffectiveTo = end;
	}
}
