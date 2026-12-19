using System;
using System.Linq;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportReportCriteria_Tests
{
	private static readonly DateOnly First = new(2026, 6, 1);
	private static readonly DateOnly Last = new(2027, 5, 31);
	private static readonly DateOnly Today = new(2026, 12, 17);

	[Fact]
	public void Catalog_contains_exactly_the_approved_reports()
	{
		var reports = TransportReportCriteria.Definitions.Select(definition => definition.Display).ToArray();
		reports.Length.ShouldBe(23);
		reports.Select(report => report.Id).Distinct().Count().ShouldBe(23);
		reports.GroupBy(report => report.Category).Select(group => group.Count()).ShouldBe([6, 3, 3, 4, 2, 4, 1]);
		reports.ShouldContain(report => report.Id == "DailyRouteOperations");
		reports.ShouldContain(report => report.Id == "FeeCollection");
		reports.ShouldNotContain(report => report.Id == "gps-tracking");
	}

	[Fact]
	public void Defaults_follow_the_selected_academic_context()
	{
		var attendance = new TransportReportRequestDto { ReportType = "DailyAttendance" };
		TransportReportCriteria.Normalize(attendance, First, Last, Today);
		attendance.From.ShouldBe(Today);
		attendance.To.ShouldBe(Today);
		var expiry = new TransportReportRequestDto { ReportType = "VehicleDocuments" };
		TransportReportCriteria.Normalize(expiry, First, Last, Today);
		expiry.ExpiryDays.ShouldBe(30);
		expiry.AsOf.ShouldBe(Today);
		var oldYear = new TransportReportRequestDto { ReportType = "RouteCapacity" };
		TransportReportCriteria.Normalize(oldYear, First, Last, Last.AddDays(10));
		oldYear.AsOf.ShouldBe(Last);
	}

	[Fact]
	public void One_sided_month_filter_uses_that_month()
	{
		var request = new TransportReportRequestDto { ReportType = "MonthlySummary", From = new DateOnly(2026, 8, 3) };
		TransportReportCriteria.Normalize(request, First, Last, Today);
		request.To.ShouldBe(new DateOnly(2026, 8, 31));
	}

	[Fact]
	public void Wrong_filters_dates_status_and_format_are_rejected()
	{
		TransportReportRequestDto[] bad =
		[
			new() { ReportType = "RouteRegister", VehicleId = Guid.NewGuid() },
			new() { ReportType = "VehicleDocuments", ExpiryDays = 21 },
			new() { ReportType = "RequestRegister", Status = "Expired" },
			new() { ReportType = "DailyAttendance", From = First.AddDays(-1) },
			new() { ReportType = "DailyAttendance", Direction = "Both" },
			new() { ReportType = "RouteRegister", Format = "csv" }
		];
		foreach (var request in bad)
			Should.Throw<BusinessException>(() => TransportReportCriteria.Normalize(request, First, Last, Today))
				.Code.ShouldBe(TransportErrorCodes.ReportRequestInvalid);
	}
}
