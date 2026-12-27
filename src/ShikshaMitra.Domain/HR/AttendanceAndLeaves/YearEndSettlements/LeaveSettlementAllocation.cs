using System;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

/// <summary>Allocate unused days before rounding the posting amount or displayed day counts.</summary>
public readonly record struct LeaveSettlementAllocation(decimal Unused, decimal Carried, decimal Encashed, decimal Forfeited)
{
	public static LeaveSettlementAllocation Calculate(decimal accrued, decimal carryIn, decimal approved,
		bool carryAllowed, decimal? carryLimit, bool encashable)
	{
		var unused = Math.Max(0m, accrued + carryIn - approved);
		var carried = carryAllowed ? Math.Clamp(carryLimit ?? unused, 0m, unused) : 0m;
		var remaining = unused - carried;
		return new(unused, carried, encashable ? remaining : 0m, encashable ? 0m : remaining);
	}

	// A missing destination never creates a credit. The workflow blocks a non-encashable carry.
	public LeaveSettlementAllocation WithoutTarget(bool encashable) =>
		new(Unused, 0m, encashable ? Unused : 0m, encashable ? 0m : Unused);
}
