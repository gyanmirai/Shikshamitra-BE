using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class LeaveSettlementAllocation_Tests
{
	[Theory]
	[InlineData(true, true, 3, 3, 4.75, 0)]
	[InlineData(true, false, 3, 3, 0, 4.75)]
	[InlineData(true, true, 15, 7.75, 0, 0)]
	[InlineData(true, true, -1, 0, 7.75, 0)]
	[InlineData(false, true, 3, 0, 7.75, 0)]
	[InlineData(false, false, 3, 0, 0, 7.75)]
	public void Every_unused_day_has_one_destination(bool carry, bool pay, int limit,
		double carried, double paid, double forfeited)
	{
		var result = LeaveSettlementAllocation.Calculate(8.25m, 2m, 2.5m, carry, limit, pay);
		result.ShouldBe(new LeaveSettlementAllocation(7.75m, (decimal)carried, (decimal)paid, (decimal)forfeited));
		(result.Carried + result.Encashed + result.Forfeited).ShouldBe(result.Unused);
	}

	[Fact]
	public void Uncapped_carry_needs_a_destination_and_excess_usage_never_creates_negative_days()
	{
		var result = LeaveSettlementAllocation.Calculate(1.25m, 2m, 0, true, null, true);
		result.Carried.ShouldBe(3.25m);
		result.WithoutTarget(true).ShouldBe(new LeaveSettlementAllocation(3.25m, 0, 3.25m, 0));
		result.WithoutTarget(false).ShouldBe(new LeaveSettlementAllocation(3.25m, 0, 0, 3.25m));
		LeaveSettlementAllocation.Calculate(1, 2, 4, true, null, true).ShouldBe(default);
	}
}
