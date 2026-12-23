using System;
using System.Linq;
using Volo.Abp;

namespace ShikshaMitra.Transport;

public sealed record TransportSeatPosition(int Row, int Position, string Type);

public sealed record TransportSeatLayoutDefinition(
	int Rows, int LeftSeats, int RightSeats, string Numbering, string DriverPosition, string DoorPosition,
	int? LastRowSeats, TransportSeatPosition[] Overrides)
{
	public int PhysicalCapacity => (Rows - (LastRowSeats.HasValue ? 1 : 0)) * (LeftSeats + RightSeats) + (LastRowSeats ?? 0);
	public int UnavailableCapacity => Overrides?.Count(cell => cell?.Type == "Unavailable") ?? 0;
	public int StaffCapacity => Overrides?.Count(cell => cell?.Type == "Staff") ?? 0;
	public int UsableCapacity => PhysicalCapacity - UnavailableCapacity;

	public void Validate()
	{
		if (Rows is < 1 or > 100 || LeftSeats is < 0 or > 100 || RightSeats is < 0 or > 100 ||
			LeftSeats + RightSeats is < 1 or > 100 || LastRowSeats is < 1 or > 100 ||
			PhysicalCapacity is < 1 or > 100)
			throw Invalid("Enter a layout with 1 to 100 physical seats.");
		if (Numbering is not ("Numeric" or "RowLetter") ||
			DriverPosition is not ("Left" or "Right") || DoorPosition is not ("Left" or "Right"))
			throw Invalid("Choose valid seat numbering, driver and door positions.");
		if (Overrides == null || Overrides.Length > PhysicalCapacity ||
			Overrides.Any(cell => cell == null || cell.Row < 1 || cell.Row > Rows || cell.Position < 1 ||
				cell.Position > (cell.Row == Rows && LastRowSeats.HasValue ? LastRowSeats.Value : LeftSeats + RightSeats) ||
				cell.Type is not ("Staff" or "Unavailable")) ||
			Overrides.Select(cell => (cell.Row, cell.Position)).Distinct().Count() != Overrides.Length)
			throw Invalid("Seat types must refer to unique positions in the configured layout.");
		if (UsableCapacity - StaffCapacity < 1)
			throw Invalid("Keep at least one usable passenger seat.");
	}

	private static BusinessException Invalid(string reason) =>
		new BusinessException(TransportErrorCodes.SeatLayoutInvalid).WithData("Reason", reason);
}
