using System;
using System.Collections.Generic;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportFeeReportReader_Tests
{
	private static readonly DateOnly Date = new(2026, 9, 1);

	[Fact]
	public void Configured_zero_fare_and_missing_fare_are_distinct()
	{
		var medium = Guid.NewGuid();
		var tenant = Guid.NewGuid();
		var stop = new TransportStop(Guid.NewGuid(), tenant, medium, "Library", "Library", null, null, 2,
			null, null, null, null);
		var version = new TransportPricingVersionDto(Guid.NewGuid(), "StopBased", "Monthly", Date, null, null);
		var price = TransportRouteStopPrice.CreateShared(Guid.NewGuid(), tenant, Guid.NewGuid(), stop.Id, Date, 0m);
		var prices = new Dictionary<(Guid, Guid), TransportRouteStopPrice> { [(Guid.Empty, stop.Id)] = price };
		var configured = TransportFeeReportReader.CoverageRow(null, stop, version, prices, [], Date);
		configured["fare"].ShouldBe("0.00");
		configured["status"].ShouldBe("Configured");
		var pending = TransportFeeReportReader.CoverageRow(null, stop, version, [], [], Date);
		pending["fare"].ShouldBeNull();
		pending["status"].ShouldBe("FarePending");
	}

	[Fact]
	public void Distance_coverage_uses_saved_route_specific_one_way_distance()
	{
		var medium = Guid.NewGuid();
		var route = new TransportRoute(Guid.NewGuid(), null, medium, "Route", "R", "Both", 3, null, null,
			"Start", "End", null, null, null, null);
		var stop = new TransportStop(Guid.NewGuid(), null, medium, "Market", "Market", null, null, 12,
			null, null, null, null);
		var version = new TransportPricingVersionDto(Guid.NewGuid(), "DistanceBased", "Monthly", Date, null, 10m);
		var row = TransportFeeReportReader.CoverageRow(route, stop, version, [],
			new() { [(route.Id, stop.Id)] = 3.456m }, Date);
		row["fare"].ShouldBe("34.56");
		row["status"].ShouldBe("Configured");
		var missingDistance = TransportFeeReportReader.CoverageRow(route, stop, version, [], [], Date);
		missingDistance["fare"].ShouldBeNull();
	}

	[Fact]
	public void Fare_register_handles_future_and_exclusive_end_dates()
	{
		var assignment = new TransportMemberRouteAssignment(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(),
			Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Date.ToDateTime(TimeOnly.MinValue), 300m, null);
		assignment.Close(Date.AddDays(2).ToDateTime(TimeOnly.MinValue), null);
		TransportFeeReportReader.AssignmentStatus(assignment, Date.AddDays(-1)).ShouldBe("Scheduled");
		TransportFeeReportReader.AssignmentStatus(assignment, Date).ShouldBe("Active");
		TransportFeeReportReader.AssignmentStatus(assignment, Date.AddDays(2)).ShouldBe("Ended");
	}

	[Fact]
	public void Collection_totals_follow_finance_principal_with_refunds_and_credits()
	{
		var today = Date.ToDateTime(TimeOnly.MinValue);
		var due = new DueFee(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(), MonthEnum.September, 2026, false,
			1000m, today.AddDays(1));
		due.ApplyPayment(400m);
		due.ApplyRefund(100m);
		due.ApplyConcession(200m);
		due.ApplyAdjustmentCredit(50m);
		var principal = FeePrincipalOverview.Calculate([due], today, 0m);
		principal.TotalFee.ShouldBe(1000m);
		principal.NetFee.ShouldBe(750m);
		principal.GrossPaidAmount.ShouldBe(400m);
		principal.RefundedAmount.ShouldBe(100m);
		principal.PaidFee.ShouldBe(300m);
		principal.TotalOutstandingFee.ShouldBe(350m);
		principal.TotalOutstandingFee.ShouldBe(due.OutstandingAmount);
		TransportFeeReportReader.CollectionStatus(due, today, 0).ShouldBe("Partial");
		TransportFeeReportReader.CollectionStatus(due, today.AddDays(2), 0).ShouldBe("Overdue");
	}
}
