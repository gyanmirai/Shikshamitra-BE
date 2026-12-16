using System;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Dashboard;

public class HRDashboardPreviewFreshness_Tests
{
	[Fact]
	public void Automatic_Refresh_Should_Use_The_Projected_Freshness_Boundary_And_Respect_Failure_Cooldown()
	{
		var preview = new HrDashboardPreview(Guid.NewGuid(), Guid.NewGuid(), HrDashboardKeys.Attendance, HrDashboardScopeKeys.HrWide);
		var projection = new HRDashboardPreviewProjectionService();
		var refreshed = new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc);
		var boundary = refreshed.AddHours(24);

		HRDashboardPreviewService.ShouldRefreshAutomatically(preview, refreshed).ShouldBeTrue();
		preview.MarkReady("{}", 1, refreshed);
		projection.ToDto(preview, boundary).IsStale.ShouldBeFalse();
		HRDashboardPreviewService.ShouldRefreshAutomatically(preview, boundary).ShouldBeFalse();
		projection.ToDto(preview, boundary.AddTicks(1)).IsStale.ShouldBeTrue();
		HRDashboardPreviewService.ShouldRefreshAutomatically(preview, boundary.AddTicks(1)).ShouldBeTrue();

		var failed = refreshed.AddMinutes(1);
		preview.MarkFailed("Unavailable", failed);
		projection.ToDto(preview, failed).IsStale.ShouldBeTrue();
		HRDashboardPreviewService.ShouldRefreshAutomatically(preview, failed).ShouldBeFalse();
		HRDashboardPreviewService.ShouldRefreshAutomatically(preview, failed.AddMinutes(5)).ShouldBeTrue();
	}
}
