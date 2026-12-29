using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using ShikshaMitra.Students.Records;

namespace ShikshaMitra.Dashboard;

public sealed record DashboardSummarySliceRegistration(
	string Name,
	int Order,
	string AffectedZone,
	string FailureMessage,
	Func<IDashboardSummarySliceProvider> Resolve,
	params string[] Templates)
{
	public bool AppliesTo(string template) =>
		Templates.Length == 0 || Array.IndexOf(Templates, template) >= 0;
}

public sealed class DashboardSummarySliceContext(
	DashboardSummaryDto summary,
	DashboardDateRangeDto dateRange)
{
	public DashboardSummaryDto Summary { get; } = summary;
	public DashboardDateRangeDto DateRange { get; } = dateRange;
	internal Dictionary<(Guid? TenantId, Guid? UserId, Guid Year, DateOnly From, DateOnly To), DashboardCollectionReadResult>
		ConfirmedCollections { get; } = [];
	private (Guid? AcademicYearId, StudentAttendanceDashboardSummaryDto Report)? attendance;

	internal async Task<StudentAttendanceDashboardSummaryDto> ReadStudentAttendanceAsync(
		IStudentListAppService students, Guid? academicYearId)
	{
		if (attendance is { } prior && prior.AcademicYearId == academicYearId)
			return prior.Report;

		var report = await students.GetAttendanceDashboardSummaryAsync(new()
		{
			AcademicYearId = academicYearId,
			StartDate = DateTime.ParseExact(DateRange.From!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
			EndDate = DateTime.ParseExact(DateRange.To!, "yyyy-MM-dd", CultureInfo.InvariantCulture)
		});
		attendance = (academicYearId, report);
		return report;
	}
}

public interface IDashboardSummarySliceProvider
{
	Task ApplyAsync(DashboardSummarySliceContext context);
}
