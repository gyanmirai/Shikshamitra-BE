using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShikshaMitra.Dashboard;

public sealed record DashboardSummarySliceRegistration(
	string Name,
	int Order,
	string AffectedZone,
	string FailureMessage,
	IDashboardSummarySliceProvider Provider);

public sealed class DashboardSummarySliceContext(
	DashboardSummaryDto summary,
	DashboardDateRangeDto dateRange)
{
	public DashboardSummaryDto Summary { get; } = summary;
	public DashboardDateRangeDto DateRange { get; } = dateRange;
	internal Dictionary<(Guid? TenantId, Guid? UserId, Guid Year, DateOnly From, DateOnly To), DashboardCollectionReadResult>
		ConfirmedCollections { get; } = [];
}

public interface IDashboardSummarySliceProvider
{
	Task ApplyAsync(DashboardSummarySliceContext context);
}
